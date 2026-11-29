using System.Diagnostics;
using System.Text;

namespace FFmpegBatchGui.Core.Processes;

public sealed record ProcessResult(int ExitCode, bool Canceled, IReadOnlyList<string> StderrTail, bool Stalled = false);

public sealed class ProcessRunOptions
{
    public Action<string>? OnStdout { get; init; }
    public Action<string>? OnStderr { get; init; }
    public bool LowPriority { get; init; }
    /// <summary>İptalde önce stdin'e 'q' gönderilir; bu süre içinde kapanmazsa süreç ağacı öldürülür.</summary>
    public TimeSpan GracefulStopTimeout { get; init; } = TimeSpan.FromSeconds(5);
    public Action<Process>? OnStarted { get; init; }
    /// <summary>Bu süre boyunca hiç çıktı gelmezse süreç takılmış sayılır ve öldürülür. null = kapalı.</summary>
    public TimeSpan? StallTimeout { get; init; }
    /// <summary>true döndüğü sürece takılma sayacı işlemez (ör. kullanıcı duraklattı).</summary>
    public Func<bool>? IsPaused { get; init; }
}

/// <summary>
/// ffmpeg/ffprobe'u ayrı süreç olarak çalıştırır. stdout ve stderr ayrı ayrı ve sürekli okunur
/// (okunmayan tampon dolarsa ffmpeg takılır). Windows'ta tüm çocuk süreçler bir Job Object'e bağlanır:
/// uygulama çökse bile ffmpeg arkada kalmaz.
/// </summary>
public static class ProcessRunner
{
    public static async Task<ProcessResult> RunAsync(string exe, IEnumerable<string> args, ProcessRunOptions? options, CancellationToken ct)
    {
        options ??= new ProcessRunOptions();
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
        var tail = new Queue<string>();
        var tailLock = new object();
        long lastActivity = Environment.TickCount64;
        var treePriorityPending = options.LowPriority ? 1 : 0;

        // İlk çıktı geldiğinde asıl ffmpeg kesinlikle çalışıyordur: araya bir "shim" girdiyse önceliği ona da uygula.
        void OnFirstOutput()
        {
            if (Interlocked.Exchange(ref treePriorityPending, 0) == 1) ProcessTree.LowerPriority(proc);
        }

        proc.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            Interlocked.Exchange(ref lastActivity, Environment.TickCount64);
            OnFirstOutput();
            lock (tailLock)
            {
                tail.Enqueue(e.Data);
                while (tail.Count > 60) tail.Dequeue();
            }
            options.OnStderr?.Invoke(e.Data);
        };
        proc.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            Interlocked.Exchange(ref lastActivity, Environment.TickCount64);
            OnFirstOutput();
            options.OnStdout?.Invoke(e.Data);
        };

        if (!proc.Start()) throw new InvalidOperationException(Loc.T("{0} başlatılamadı.", exe));
        ChildProcessTracker.Track(proc);
        if (options.LowPriority)
        {
            try { proc.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { /* yetki yoksa önemsiz */ }
        }
        options.OnStarted?.Invoke(proc);

        proc.BeginErrorReadLine();
        proc.BeginOutputReadLine();

        var canceled = false;
        var stalled = false;
        using var watchdogCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (options.StallTimeout is { } stallAfter)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    while (!proc.HasExited)
                    {
                        await Task.Delay(TimeSpan.FromSeconds(2), watchdogCts.Token).ConfigureAwait(false);
                        if (options.IsPaused?.Invoke() == true) { Interlocked.Exchange(ref lastActivity, Environment.TickCount64); continue; }
                        if (Environment.TickCount64 - Interlocked.Read(ref lastActivity) > stallAfter.TotalMilliseconds)
                        {
                            stalled = true;
                            try { proc.Kill(entireProcessTree: true); } catch { }
                            return;
                        }
                    }
                }
                catch (OperationCanceledException) { }
            });
        }

        try
        {
            await proc.WaitForExitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            canceled = true;
            await StopGracefullyAsync(proc, options.GracefulStopTimeout).ConfigureAwait(false);
        }
        finally
        {
            watchdogCts.Cancel();
        }

        // Asenkron okuyucuların son satırları boşaltması için
        proc.WaitForExit();

        string[] tailCopy;
        lock (tailLock) tailCopy = tail.ToArray();
        return new ProcessResult(canceled ? -1 : proc.ExitCode, canceled, tailCopy, stalled);
    }

    private static async Task StopGracefullyAsync(Process proc, TimeSpan timeout)
    {
        try
        {
            if (proc.HasExited) return;
            ProcessSuspender.Resume(proc); // duraklatılmışsa 'q'yu okuyabilsin
            await proc.StandardInput.WriteAsync('q').ConfigureAwait(false);
            await proc.StandardInput.FlushAsync().ConfigureAwait(false);
        }
        catch { /* stdin kapalı olabilir */ }

        using var cts = new CancellationTokenSource(timeout);
        try
        {
            await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { proc.Kill(entireProcessTree: true); } catch { /* zaten kapandı */ }
        }
    }

    /// <summary>Kısa komutlar için (ffprobe, -encoders): tüm stdout'u döndürür.</summary>
    public static async Task<(int ExitCode, string Stdout, string Stderr)> CaptureAsync(string exe, IEnumerable<string> args, CancellationToken ct, TimeSpan? timeout = null)
    {
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(timeout ?? TimeSpan.FromSeconds(60));
        var result = await RunAsync(exe, args, new ProcessRunOptions
        {
            OnStdout = l => { lock (stdout) stdout.AppendLine(l); },
            OnStderr = l => { lock (stderr) stderr.AppendLine(l); },
            GracefulStopTimeout = TimeSpan.FromSeconds(1)
        }, linked.Token).ConfigureAwait(false);
        return (result.ExitCode, stdout.ToString(), stderr.ToString());
    }
}
