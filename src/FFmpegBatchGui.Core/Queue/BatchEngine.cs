using System.Collections.Concurrent;
using System.Diagnostics;
using FFmpegBatchGui.Core.Models;
using FFmpegBatchGui.Core.Output;
using FFmpegBatchGui.Core.Probing;
using FFmpegBatchGui.Core.Processes;
using FFmpegBatchGui.Core.Transcoding;

namespace FFmpegBatchGui.Core.Queue;

public sealed record BatchSummary(int Completed, int Failed, int Skipped, int Canceled, long InputBytes, long OutputBytes, TimeSpan Elapsed);

/// <summary>
/// Kuyruk motoru. Her iş, kodlayıcısının türüne göre (ekran kartı / işlemci) ayrı bir kapıdan geçer;
/// böylece NVENC oturum sınırı ile CPU kodlayıcılarının çok çekirdek kullanımı ayrı ayrı yönetilir.
/// </summary>
public sealed class BatchEngine
{
    private readonly FFmpegLocator _locator;
    private readonly MediaProbe _probe;
    private readonly Func<EncoderCatalog> _catalog;
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _jobCts = new();
    private readonly ConcurrentDictionary<Guid, Process> _processes = new();
    private readonly HashSet<string> _reservedOutputs = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _queueCts;

    public ConcurrencyGate GpuGate { get; } = new(2);
    public ConcurrencyGate CpuGate { get; } = new(1);
    public bool IsRunning { get; private set; }
    public bool IsPaused { get; private set; }

    public event Action<ConversionJob>? JobFinished;
    public event Action<BatchSummary>? QueueFinished;

    public BatchEngine(FFmpegLocator locator, MediaProbe probe, Func<EncoderCatalog> catalog)
    {
        _locator = locator;
        _probe = probe;
        _catalog = catalog;
    }

    public async Task<BatchSummary> RunAsync(IReadOnlyList<ConversionJob> jobs, BatchOptions options, CancellationToken ct = default)
    {
        if (IsRunning) throw new InvalidOperationException("Kuyruk zaten çalışıyor.");
        var ffmpeg = _locator.FFmpeg ?? throw new FileNotFoundException("ffmpeg bulunamadı.");
        IsRunning = true;
        var sw = Stopwatch.StartNew();
        _queueCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        GpuGate.Limit = options.GpuParallel;
        CpuGate.Limit = options.CpuParallel;
        lock (_reservedOutputs) _reservedOutputs.Clear();

        var ordered = (options.Order switch
        {
            QueueOrder.ShortestFirst => jobs.OrderBy(j => j.Media?.Duration ?? TimeSpan.MaxValue),
            QueueOrder.SmallestFirst => jobs.OrderBy(j => j.Media?.SizeBytes ?? long.MaxValue),
            _ => jobs.OrderBy(j => j.AddedAt)
        }).Where(j => j.CanStart).ToList();

        foreach (var j in ordered) { j.ResetForRun(); j.Status = JobStatus.Queued; }

        try
        {
            var tasks = ordered.Select(j => RunJobWithPolicyAsync(ffmpeg, j, options, _queueCts.Token)).ToList();
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
        finally
        {
            IsRunning = false;
            IsPaused = false;
            _queueCts.Dispose();
            _queueCts = null;
        }

        var summary = new BatchSummary(
            ordered.Count(j => j.Status == JobStatus.Completed),
            ordered.Count(j => j.Status == JobStatus.Failed),
            ordered.Count(j => j.Status == JobStatus.Skipped),
            ordered.Count(j => j.Status == JobStatus.Canceled),
            ordered.Where(j => j.Status == JobStatus.Completed).Sum(j => j.Media?.SizeBytes ?? 0),
            ordered.Sum(j => j.OutputSize),
            sw.Elapsed);

        if (options.WriteReport && ordered.Count > 0) TryWriteReport(ordered);
        QueueFinished?.Invoke(summary);
        return summary;
    }

    public void CancelAll() => _queueCts?.Cancel();

    public void CancelJob(ConversionJob job)
    {
        if (_jobCts.TryGetValue(job.Id, out var cts)) cts.Cancel();
    }

    public void PauseAll()
    {
        foreach (var p in _processes.Values) ProcessSuspender.Suspend(p);
        IsPaused = true;
        foreach (var id in _processes.Keys) SetStatus(id, JobStatus.Paused);
    }

    public void ResumeAll()
    {
        foreach (var p in _processes.Values) ProcessSuspender.Resume(p);
        IsPaused = false;
        foreach (var id in _processes.Keys) SetStatus(id, JobStatus.Running);
    }

    private readonly ConcurrentDictionary<Guid, ConversionJob> _running = new();
    private void SetStatus(Guid id, JobStatus status)
    {
        if (_running.TryGetValue(id, out var j)) j.Status = status;
    }

    private async Task RunJobWithPolicyAsync(string ffmpeg, ConversionJob job, BatchOptions options, CancellationToken queueToken)
    {
        await RunJobAsync(ffmpeg, job, options, queueToken, forceCpu: false).ConfigureAwait(false);

        if (job.Status == JobStatus.Failed && options.OnError == ErrorPolicy.RetryOnce && !queueToken.IsCancellationRequested)
        {
            var hw = job.EncoderUsed is not null && (job.EncoderUsed.Contains("nvenc") || job.EncoderUsed.Contains("qsv") || job.EncoderUsed.Contains("amf"));
            job.AppendLog(hw ? "Donanım kodlayıcısı başarısız oldu, işlemciyle yeniden deneniyor." : "Bir kez yeniden deneniyor.");
            job.ResetForRun();
            await RunJobAsync(ffmpeg, job, options, queueToken, forceCpu: hw).ConfigureAwait(false);
        }

        if (job.Status == JobStatus.Failed && options.OnError == ErrorPolicy.StopQueue)
            _queueCts?.Cancel();

        JobFinished?.Invoke(job);
    }

    private async Task RunJobAsync(string ffmpeg, ConversionJob job, BatchOptions options, CancellationToken queueToken, bool forceCpu)
    {
        using var jobCts = CancellationTokenSource.CreateLinkedTokenSource(queueToken);
        _jobCts[job.Id] = jobCts;
        var ct = jobCts.Token;
        ConcurrencyGate? gate = null;
        string? tempOutput = null;
        string? passLog = null;

        try
        {
            job.Media ??= await _probe.ProbeAsync(job.SourcePath, ct).ConfigureAwait(false);
            var media = job.Media;

            var normalized = SettingsNormalizer.Normalize(job.Settings, media);
            var s = normalized.Settings;
            foreach (var w in normalized.Warnings) job.AppendLog("Uyarı: " + w);
            if (forceCpu) s.Video.Backend = EncoderBackend.Cpu;

            var encoder = media.HasVideo ? _catalog().Resolve(s.Video.Codec, s.Video.Backend) : null;
            if (encoder is null && s.Video.Codec != VideoCodec.None && media.HasVideo)
                throw new InvalidOperationException("Uygun video kodlayıcısı bulunamadı.");
            job.EncoderUsed = encoder?.Name ?? (s.Audio.Codec.ToString());

            gate = encoder?.Resource == ResourceKind.Gpu ? GpuGate : CpuGate;
            await gate.WaitAsync(ct).ConfigureAwait(false);

            job.Status = IsPaused ? JobStatus.Paused : JobStatus.Running;
            job.StartedAt = DateTime.Now;
            _running[job.Id] = job;

            // Çıktı yolu
            string? output;
            lock (_reservedOutputs)
            {
                output = OutputPathResolver.Resolve(new OutputRequest
                {
                    SourcePath = job.SourcePath,
                    SourceRoot = job.SourceRoot,
                    Preset = job.Preset,
                    Settings = s,
                    Media = media
                }, options, reserved: _reservedOutputs);
            }
            if (output is null)
            {
                job.Status = JobStatus.Skipped;
                job.Error = "Aynı adlı çıktı zaten var; ayarlara göre atlandı.";
                return;
            }
            job.OutputPath = output;
            var outDir = Path.GetDirectoryName(output)!;
            Directory.CreateDirectory(outDir);

            if (options.CheckDiskSpace) EnsureDiskSpace(outDir, TargetSizeCalculator.EstimateBytes(s, media));

            var sidecar = s.Subtitles.IncludeSidecar || s.Subtitles.Mode == SubtitleMode.BurnIn ? FindSidecar(job.SourcePath) : null;

            CropRect? crop = null;
            if (s.Picture.AutoCrop && encoder is not null && encoder.Name != "copy")
            {
                job.Phase = "Siyah bantlar aranıyor";
                crop = await Analyzers.DetectCropAsync(ffmpeg, media, ct).ConfigureAwait(false);
                if (crop is not null) job.AppendLog($"Kırpma bulundu: {crop.Filter}");
            }

            LoudnormMeasurement? loud = null;
            if (s.Audio.Normalize && s.Audio.TwoPassNormalize && media.HasAudio)
            {
                job.Phase = "Ses seviyesi ölçülüyor";
                loud = await Analyzers.MeasureLoudnessAsync(ffmpeg, media, s, ct).ConfigureAwait(false);
                job.AppendLog(loud is null ? "Ses ölçümü yapılamadı; tek geçişli eşitleme kullanılacak."
                                           : $"Ölçülen yükseklik: {loud.InputI:0.0} LUFS, tepe {loud.InputTp:0.0} dBTP");
            }

            var twoPass = s.Video.TwoPass
                          && s.Video.RateControl is RateControl.TargetSize or RateControl.AverageBitrate
                          && encoder?.Name is "libx264" or "libx265" or "libvpx-vp9";
            passLog = twoPass ? Path.Combine(Path.GetTempPath(), "ffbatch_" + job.Id.ToString("N")) : null;

            var ext = Path.GetExtension(output);
            tempOutput = Path.Combine(outDir, Path.GetFileNameWithoutExtension(output) + ".part" + ext);
            var duration = TargetSizeCalculator.EffectiveDuration(s, media);
            int[] passes = twoPass ? [1, 2] : [0];

            foreach (var pass in passes)
            {
                job.Phase = pass switch { 1 => "1. geçiş (analiz)", 2 => "2. geçiş", _ => null };
                var args = ArgumentBuilder.Build(new BuildRequest
                {
                    Media = media,
                    Settings = s,
                    Encoder = encoder,
                    OutputPath = tempOutput,
                    Pass = pass,
                    PassLogFile = passLog,
                    Crop = crop,
                    Loudness = loud,
                    SidecarSubtitle = sidecar
                });
                List<string> full = ["-hide_banner", "-nostats", "-progress", "pipe:1", "-y", .. args];
                if (pass != 1) job.Command = ArgSplitter.ToCommandLine("ffmpeg", args);
                job.AppendLog("$ " + ArgSplitter.ToCommandLine("ffmpeg", args).Replace("\n  ", " "));

                var parser = new ProgressParser();
                var (from, span) = pass switch { 1 => (0.0, 0.5), 2 => (0.5, 0.5), _ => (0.0, 1.0) };
                var lastUi = DateTime.MinValue;

                var result = await ProcessRunner.RunAsync(ffmpeg, full, new ProcessRunOptions
                {
                    LowPriority = options.Priority == ProcessPriorityMode.Low,
                    StallTimeout = TimeSpan.FromMinutes(2),
                    IsPaused = () => IsPaused,
                    OnStarted = p =>
                    {
                        _processes[job.Id] = p;
                        if (IsPaused) ProcessSuspender.Suspend(p);
                    },
                    OnStderr = line =>
                    {
                        if (line.Contains("rror", StringComparison.Ordinal) || line.Contains("arning", StringComparison.Ordinal) || line.StartsWith("Input #", StringComparison.Ordinal) || line.StartsWith("Output #", StringComparison.Ordinal))
                            job.AppendLog(line);
                    },
                    OnStdout = line =>
                    {
                        var snap = parser.Feed(line);
                        if (snap is null) return;
                        var now = DateTime.UtcNow;
                        if (!snap.IsEnd && (now - lastUi).TotalMilliseconds < 250) return; // UI'ı boğma
                        lastUi = now;
                        var (frac, remaining) = ProgressParser.Estimate(snap, duration);
                        job.Progress = from + frac * span;
                        job.Fps = snap.Fps;
                        job.Speed = snap.Speed;
                        job.Remaining = pass == 1 && remaining is { } r ? r * 2 : remaining;
                    }
                }, ct).ConfigureAwait(false);
                _processes.TryRemove(job.Id, out _);

                if (result.Canceled) throw new OperationCanceledException(ct);
                if (result.Stalled)
                {
                    foreach (var l in result.StderrTail.TakeLast(15)) job.AppendLog(l);
                    job.Error = "FFmpeg 2 dakikadır yanıt vermiyordu ve durduruldu.";
                    job.SuggestedFix = "Kodlayıcıyı ya da hız ayarını değiştirip yeniden deneyin.";
                    job.Status = JobStatus.Failed;
                    return;
                }
                if (result.ExitCode != 0)
                {
                    var explained = ErrorExplainer.Explain(result.StderrTail);
                    foreach (var l in result.StderrTail.TakeLast(15)) job.AppendLog(l);
                    job.Error = explained.Message;
                    job.SuggestedFix = explained.Fix;
                    job.Status = JobStatus.Failed;
                    return;
                }
            }

            job.Phase = null;
            if (options.Verify)
            {
                job.Phase = "Doğrulanıyor";
                var expectedAudio = s.Audio.Codec == AudioCodec.None ? 0 : s.Audio.Tracks == AudioTrackSelection.All ? media.Audio.Count : Math.Min(1, media.Audio.Count);
                var check = await _probe.VerifyAsync(tempOutput, duration, encoder is not null, expectedAudio, ct).ConfigureAwait(false);
                job.AppendLog(check.Message);
                if (!check.Ok)
                {
                    job.Error = check.Message;
                    job.SuggestedFix = "Günlüğü inceleyin; kaynak dosya bozuk olabilir.";
                    job.Status = JobStatus.Failed;
                    return;
                }
            }

            File.Move(tempOutput, output, overwrite: options.Conflict == ConflictPolicy.Overwrite);
            tempOutput = null;

            if (options.PreserveFileDates)
            {
                try
                {
                    File.SetCreationTime(output, File.GetCreationTime(job.SourcePath));
                    File.SetLastWriteTime(output, File.GetLastWriteTime(job.SourcePath));
                }
                catch (IOException) { }
            }

            job.OutputSize = new FileInfo(output).Length;
            ApplySourceAction(job, options);
            job.Progress = 1;
            job.Remaining = TimeSpan.Zero;
            job.Phase = null;
            job.Status = JobStatus.Completed;
        }
        catch (OperationCanceledException)
        {
            job.Status = JobStatus.Canceled;
            job.Phase = null;
        }
        catch (Exception ex)
        {
            job.Error = ex.Message;
            job.Status = JobStatus.Failed;
            job.Phase = null;
            job.AppendLog("Hata: " + ex);
        }
        finally
        {
            gate?.Release();
            job.FinishedAt = DateTime.Now;
            _jobCts.TryRemove(job.Id, out _);
            _processes.TryRemove(job.Id, out _);
            _running.TryRemove(job.Id, out _);
            if (tempOutput is not null) TryDelete(tempOutput);
            if (passLog is not null) CleanupPassLogs(passLog);
        }
    }

    private static void EnsureDiskSpace(string dir, long needed)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(dir));
            if (string.IsNullOrEmpty(root)) return;
            var drive = new DriveInfo(root);
            if (drive.IsReady && drive.AvailableFreeSpace < needed * 1.2)
                throw new IOException($"{drive.Name} sürücüsünde yer yetmeyebilir: tahmini {needed / 1048576} MB gerekli, {drive.AvailableFreeSpace / 1048576} MB boş.");
        }
        catch (ArgumentException) { }
    }

    public static string? FindSidecar(string source)
    {
        var dir = Path.GetDirectoryName(source);
        if (dir is null) return null;
        var stem = Path.GetFileNameWithoutExtension(source);
        foreach (var ext in new[] { ".srt", ".ass", ".ssa", ".vtt" })
        {
            var p = Path.Combine(dir, stem + ext);
            if (File.Exists(p)) return p;
            var tr = Path.Combine(dir, stem + ".tr" + ext);
            if (File.Exists(tr)) return tr;
        }
        return null;
    }

    private static void ApplySourceAction(ConversionJob job, BatchOptions o)
    {
        try
        {
            switch (o.Source)
            {
                case SourceAction.MoveToArchive:
                    var archive = string.IsNullOrWhiteSpace(o.ArchiveFolder)
                        ? Path.Combine(Path.GetDirectoryName(job.SourcePath)!, "Arşiv")
                        : o.ArchiveFolder;
                    Directory.CreateDirectory(archive);
                    var target = Path.Combine(archive, Path.GetFileName(job.SourcePath));
                    if (!File.Exists(target)) File.Move(job.SourcePath, target);
                    job.AppendLog("Kaynak arşive taşındı: " + target);
                    break;
                case SourceAction.RecycleBin when OperatingSystem.IsWindows():
                    Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(job.SourcePath,
                        Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                        Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                    job.AppendLog("Kaynak Geri Dönüşüm Kutusu'na gönderildi.");
                    break;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            job.AppendLog("Kaynak dosya taşınamadı: " + ex.Message);
        }
    }

    private static void TryWriteReport(IReadOnlyList<ConversionJob> jobs)
    {
        try
        {
            var dir = jobs.Select(j => j.OutputPath).FirstOrDefault(p => p is not null) is { } first
                ? Path.GetDirectoryName(first)!
                : Path.GetDirectoryName(jobs[0].SourcePath)!;
            var path = Path.Combine(dir, $"rapor_{DateTime.Now:yyyy-MM-dd_HH-mm}.csv");
            ReportWriter.WriteCsv(path, jobs);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private static void CleanupPassLogs(string prefix)
    {
        try
        {
            var dir = Path.GetDirectoryName(prefix)!;
            foreach (var f in Directory.EnumerateFiles(dir, Path.GetFileName(prefix) + "*")) TryDelete(f);
        }
        catch (IOException) { }
    }
}
