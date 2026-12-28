using System.Diagnostics;
using System.Text;

namespace FFmpegBatchGui.Core.Processes;

/// <param name="Frames">Teslim edilen tam kare sayısı.</param>
/// <param name="Error">stderr'in son satırları; başarısızlığın nedeni burada yazar.</param>
public sealed record RawFrameResult(int ExitCode, long Frames, string Error);

/// <summary>
/// ffmpeg'in stdout'a yazdığı ham kareleri (<c>-f rawvideo</c>) tek tek okur. Alıcı bir kareyle işini bitirmeden
/// sonraki okunmaz; boru dolunca ffmpeg kendiliğinden bekler. Böylece hızı alıcı belirler ve bellekte kare birikmez.
/// </summary>
public static class RawFrameReader
{
    /// <param name="frameBytes">Bir karenin bayt sayısı (genişlik × yükseklik × 4).</param>
    /// <param name="onFrame">Karenin sırası ve içeriği. Tampon yeniden kullanılır; içerik çağrı bitince geçersizdir.</param>
    /// <exception cref="OperationCanceledException">İptal edildi; süreç kapatılmıştır.</exception>
    public static async Task<RawFrameResult> ReadAsync(string exe, IEnumerable<string> args, int frameBytes,
        Func<long, byte[], CancellationToken, Task> onFrame, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(frameBytes, 1);
        ct.ThrowIfCancellationRequested();
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardErrorEncoding = Encoding.UTF8
        };
        psi.ArgumentList.Add("-nostdin");
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var proc = new Process { StartInfo = psi };
        var tail = new Queue<string>();
        proc.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            lock (tail)
            {
                tail.Enqueue(e.Data);
                while (tail.Count > 30) tail.Dequeue();
            }
        };
        if (!proc.Start()) throw new InvalidOperationException(Loc.T("{0} başlatılamadı.", exe));
        ChildProcessTracker.Track(proc);
        proc.BeginErrorReadLine();

        long frames = 0;
        try
        {
            // Süreç iptalde öldürülür: Windows'ta borudan okuma iptal belirtecini beklerken takılı kalabilir.
            using var kill = ct.Register(() => Kill(proc));
            // Process.Dispose bu akışı kapatmaz. Aracı program ("shim") öldürülürken ayakta kalan bir ffmpeg, kapanmayan
            // boruya yazarken asılı kalır ve okuduğu dosyaları açık tutardı; boru kapanınca yazamaz ve kendisi çıkar.
            using var stream = proc.StandardOutput.BaseStream;
            var buffer = new byte[frameBytes];
            while (await stream.ReadAtLeastAsync(buffer, frameBytes, throwOnEndOfStream: false, ct).ConfigureAwait(false) == frameBytes)
            {
                await onFrame(frames++, buffer, ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
            }
            ct.ThrowIfCancellationRequested();
            await proc.WaitForExitAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Kill(proc);
            // Dosyalar bırakılmış olsun: çağıran, geçici örneği hemen silebilir.
            try { proc.WaitForExit(3000); } catch (InvalidOperationException) { }
            if (ex is IOException && ct.IsCancellationRequested) throw new OperationCanceledException(ct);
            throw;
        }
        lock (tail) return new RawFrameResult(proc.ExitCode, frames, string.Join(Environment.NewLine, tail));
    }

    private static void Kill(Process proc)
    {
        try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException or AggregateException) { }
    }
}
