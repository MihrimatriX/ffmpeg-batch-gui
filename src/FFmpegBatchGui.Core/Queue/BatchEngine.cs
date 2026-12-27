using System.Collections.Concurrent;
using System.Diagnostics;
using FFmpegBatchGui.Core.Models;
using FFmpegBatchGui.Core.Output;
using FFmpegBatchGui.Core.Probing;
using FFmpegBatchGui.Core.Processes;
using FFmpegBatchGui.Core.Transcoding;

namespace FFmpegBatchGui.Core.Queue;

public sealed record BatchSummary(int Completed, int Failed, int Skipped, int Canceled, long InputBytes, long OutputBytes, TimeSpan Elapsed)
{
    /// <summary>
    /// Kuyruk kendiliğinden bitmedi: kullanıcı durdurdu ya da kalan son işi iptal etti. "Bitince bilgisayarı kapat"
    /// yalnızca işler gerçekten bittiğinde uygulanmalıdır.
    /// </summary>
    public bool StoppedByUser { get; init; }
}

/// <summary>
/// Kuyruk motoru. Her iş, kodlayıcısının türüne göre (ekran kartı / işlemci) ayrı bir kapıdan geçer;
/// böylece NVENC oturum sınırı ile CPU kodlayıcılarının çok çekirdek kullanımı ayrı ayrı yönetilir.
/// Kuyruk çalışırken yeni iş eklenebilir (<see cref="TryEnqueue"/>), tek bir iş durdurulabilir ve
/// bekleyenlerin sırası değiştirilebilir (<see cref="ConversionJob.QueuePosition"/>).
/// </summary>
public sealed class BatchEngine
{
    private readonly FFmpegLocator _locator;
    private readonly MediaProbe _probe;
    private readonly Func<EncoderCatalog> _catalog;
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _jobCts = new();
    private readonly ConcurrentDictionary<Guid, Process> _processes = new();
    private readonly ConcurrentDictionary<Guid, ConversionJob> _running = new();
    private readonly HashSet<string> _reservedOutputs = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Her işin ayırdığı çıktı adı (<see cref="_reservedOutputs"/> kilidiyle korunur).</summary>
    private readonly Dictionary<Guid, string> _reservedByJob = [];

    private readonly object _sync = new();
    private readonly List<Task> _tasks = [];
    private readonly Dictionary<Guid, Task> _jobTasks = [];
    private readonly List<ConversionJob> _session = [];
    /// <summary>Ad şablonundaki {sayaç}: işin listedeki yeri. Bir turda iki iş aynı sayıyı almaz.</summary>
    private readonly Dictionary<Guid, int> _counters = [];
    private CancellationTokenSource? _queueCts;
    private BatchOptions _options = new();
    private string _ffmpeg = "";
    private bool _accepting;
    /// <summary>Bu tur <see cref="CancelAll"/> ile durduruldu.</summary>
    private bool _stopRequested;
    /// <summary>En son biten işi kullanıcı mı iptal etti? Tur bittiğinde kalan son işin nasıl bittiğini söyler.</summary>
    private volatile bool _lastJobCanceled;
    private TaskCompletionSource? _resume;

    public ConcurrencyGate GpuGate { get; } = new(2);
    public ConcurrencyGate CpuGate { get; } = new(1);
    public bool IsRunning { get; private set; }
    public bool IsPaused { get; private set; }

    /// <summary>İş bitti, başarısız oldu, atlandı ya da iptal edildi (hiç başlamadan sıradan çıkan işler için tetiklenmez).</summary>
    public event Action<ConversionJob>? JobFinished;
    public event Action<BatchSummary>? QueueFinished;

    /// <summary>
    /// "Hedef kalite" aramasında kaliteyi neyle ölçeceğini seçer; null dönerse arama yapılmaz ve sabit kaliteyle devam edilir.
    /// Varsayılan: ffmpeg libvmaf ile derlendiyse VMAF.
    /// </summary>
    public Func<EncoderCatalog, QualityMetric?> QualityMetricFor { get; init; } = QualityMetric.BestFor;

    /// <summary>Uygulamanın kendi dosyaları ve küçülmeyen kaynaklar. Verilmezse yalnızca bu motor yaşadığı sürece hatırlanır.</summary>
    public FileLedger Ledger { get; init; } = new();

    /// <summary>Orijinal başka bir programda açıksa kenara alınmadan önce kapanması en çok bu kadar beklenir.</summary>
    public TimeSpan LockedSourceWait { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>Süren (ya da en son biten) turdaki işler.</summary>
    public IReadOnlyList<ConversionJob> Session
    {
        get { lock (_sync) return [.. _session]; }
    }

    public BatchEngine(FFmpegLocator locator, MediaProbe probe, Func<EncoderCatalog> catalog)
    {
        _locator = locator;
        _probe = probe;
        _catalog = catalog;
    }

    public async Task<BatchSummary> RunAsync(IReadOnlyList<ConversionJob> jobs, BatchOptions options, CancellationToken ct = default)
    {
        var ffmpeg = _locator.FFmpeg ?? throw new FileNotFoundException(Loc.T("ffmpeg bulunamadı."));
        List<ConversionJob> ordered;
        CancellationTokenSource queueCts;
        lock (_sync)
        {
            if (IsRunning) throw new InvalidOperationException(Loc.T("Kuyruk zaten çalışıyor."));
            IsRunning = true;
            IsPaused = false;
            _resume = null;
            _stopRequested = _lastJobCanceled = false;
            _ffmpeg = ffmpeg;
            _options = options;
            _queueCts = queueCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _session.Clear();
            _counters.Clear();
            _tasks.Clear();
            _jobTasks.Clear();
            _accepting = true;

            // İlk grup sırayla başlatılır; sonradan eklenenler ve kapıda bekleyenler önceliğe göre ilerler.
            ordered = jobs.Where(j => j.CanStart).OrderBy(Priority).ThenBy(j => j.AddedAt).ToList();
            foreach (var j in ordered) MarkQueued(j);
        }
        var sw = Stopwatch.StartNew();
        GpuGate.Limit = options.GpuParallel;
        CpuGate.Limit = options.CpuParallel;
        lock (_reservedOutputs)
        {
            _reservedOutputs.Clear();
            _reservedByJob.Clear();
        }

        try
        {
            // Buraya kadarki kısım çağıranın iş parçacığında (arayüz) biter ve kuyruk o andan itibaren iş kabul eder.
            // İşlerin başlatılması (klasör oluşturma, süreç açma) ise havuzda, tek döngüde ve sırayla yapılır.
            await Task.Run(() =>
            {
                foreach (var j in ordered)
                {
                    var task = RunJobWithPolicyAsync(j);
                    lock (_sync)
                    {
                        _tasks.Add(task);
                        _jobTasks[j.Id] = task;
                    }
                }
            }, CancellationToken.None).ConfigureAwait(false);

            // Çalışırken eklenen işler de bitene kadar beklenir.
            while (true)
            {
                Task[] pending;
                lock (_sync)
                {
                    _tasks.RemoveAll(t => t.IsCompleted);
                    if (_tasks.Count == 0)
                    {
                        _accepting = false;
                        break;
                    }
                    pending = [.. _tasks];
                }
                await Task.WhenAll(pending).ConfigureAwait(false);
            }
        }
        finally
        {
            lock (_sync)
            {
                _accepting = false;
                IsRunning = false;
                IsPaused = false;
                _resume?.TrySetResult();
                _resume = null;
                _queueCts = null;
            }
            queueCts.Dispose();
        }

        var session = Session;
        bool stopped;
        lock (_sync) stopped = _stopRequested;
        var summary = new BatchSummary(
            session.Count(j => j.Status == JobStatus.Completed),
            session.Count(j => j.Status == JobStatus.Failed),
            session.Count(j => j.Status == JobStatus.Skipped),
            session.Count(j => j.Status == JobStatus.Canceled),
            session.Where(j => j.Status == JobStatus.Completed).Sum(j => j.Media?.SizeBytes ?? 0),
            session.Where(j => j.Status == JobStatus.Completed).Sum(j => j.OutputSize),
            sw.Elapsed)
        {
            StoppedByUser = stopped || _lastJobCanceled || ct.IsCancellationRequested
        };

        if (options.WriteReport && session.Count > 0) TryWriteReport(session.Where(j => j.IsFinished).ToList());
        QueueFinished?.Invoke(summary);
        return summary;
    }

    /// <summary>
    /// Çalışan kuyruğa iş ekler. Kuyruk çalışmıyorsa (ya da tam o anda bitiyorsa) false döner;
    /// çağıran o zaman <see cref="RunAsync"/> ile yeni bir tur başlatır.
    /// </summary>
    public bool TryEnqueue(ConversionJob job)
    {
        lock (_sync)
        {
            if (!_accepting || _queueCts is null || _queueCts.IsCancellationRequested) return false;
            if (!job.CanStart) return job.IsActive;
            MarkQueued(job);
            // Aynı iş az önce iptal edilip yeniden eklendiyse önceki turun temizliği (geçici dosya, kapı) bitmeden başlamasın.
            _jobTasks.TryGetValue(job.Id, out var previous);
            // Çağıran çoğunlukla arayüz iş parçacığıdır; işin eşzamanlı kısmı (klasör oluşturma, süreç başlatma) orada çalışmasın.
            var task = Task.Run(async () =>
            {
                if (previous is not null) await previous.ConfigureAwait(false);
                await RunJobWithPolicyAsync(job).ConfigureAwait(false);
            });
            _tasks.Add(task);
            _jobTasks[job.Id] = task;
            return true;
        }
    }

    private void MarkQueued(ConversionJob job)
    {
        job.ResetForRun();
        job.Status = JobStatus.Queued;
        if (!_session.Contains(job)) _session.Add(job);
        if (_counters.ContainsKey(job.Id)) return;
        var counter = job.ListNumber;
        while (_counters.ContainsValue(counter)) counter++;
        _counters[job.Id] = counter;
    }

    /// <inheritdoc cref="FileLedger.IsOwn"/>
    public bool IsOwnFile(string path) => Ledger.IsOwn(path);

    /// <summary>İşin önceki denemesinden kalan ad ayırmasını kaldırır; yoksa yeniden denenen iş kendi adını "dolu" görür.</summary>
    private void ReleaseReservation(ConversionJob job)
    {
        lock (_reservedOutputs)
        {
            if (_reservedByJob.Remove(job.Id, out var path)) _reservedOutputs.Remove(path);
        }
    }

    /// <summary>Kapıda bekleyenler arasında sıra: küçük değer önce.</summary>
    private double Priority(ConversionJob j) => _options.Order switch
    {
        QueueOrder.ShortestFirst => j.Media?.Duration.TotalSeconds ?? double.MaxValue,
        QueueOrder.SmallestFirst => j.Media?.SizeBytes ?? double.MaxValue,
        _ => j.QueuePosition
    };

    /// <summary>Kullanıcı kuyruğu durdurdu (ya da uygulamadan çıkıyor); özet <see cref="BatchSummary.StoppedByUser"/> ile biter.</summary>
    public void CancelAll()
    {
        lock (_sync) _stopRequested |= _queueCts is not null;
        CancelQueue();
    }

    private void CancelQueue()
    {
        CancellationTokenSource? cts;
        lock (_sync) cts = _queueCts;
        try { cts?.Cancel(); } catch (ObjectDisposedException) { }
    }

    public void CancelJob(ConversionJob job)
    {
        if (!_jobCts.TryGetValue(job.Id, out var cts)) return;
        try { cts.Cancel(); } catch (ObjectDisposedException) { }
    }

    public void PauseAll()
    {
        lock (_sync)
        {
            if (!IsRunning || IsPaused) return;
            IsPaused = true;
            _resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        foreach (var p in _processes.Values) ProcessSuspender.Suspend(p);
        foreach (var id in _processes.Keys) SetStatus(id, JobStatus.Paused);
    }

    public void ResumeAll()
    {
        TaskCompletionSource? resume;
        lock (_sync)
        {
            if (!IsPaused) return;
            IsPaused = false;
            resume = _resume;
            _resume = null;
        }
        foreach (var p in _processes.Values) ProcessSuspender.Resume(p);
        foreach (var id in _processes.Keys) SetStatus(id, JobStatus.Running);
        resume?.TrySetResult();
    }

    /// <summary>Duraklatılmışken yeni iş başlatılmaz; devam edilene kadar burada beklenir.</summary>
    private Task WaitWhilePausedAsync(CancellationToken ct)
    {
        Task? resume;
        lock (_sync) resume = IsPaused ? _resume?.Task : null;
        return resume is null ? Task.CompletedTask : resume.WaitAsync(ct);
    }

    private void SetStatus(Guid id, JobStatus status)
    {
        if (_running.TryGetValue(id, out var j) && j.Status is JobStatus.Running or JobStatus.Paused) j.Status = status;
    }

    private async Task RunJobWithPolicyAsync(ConversionJob job)
    {
        try
        {
            var options = _options;
            var queueToken = _queueCts?.Token ?? new CancellationToken(canceled: true);
            await RunJobAsync(job, options, queueToken, forceCpu: false).ConfigureAwait(false);

            if (job.Status == JobStatus.Failed && job.KeptOutput is null && options.OnError == ErrorPolicy.RetryOnce && !queueToken.IsCancellationRequested)
            {
                var hw = job.EncoderUsed is not null && (job.EncoderUsed.Contains("nvenc") || job.EncoderUsed.Contains("qsv") || job.EncoderUsed.Contains("amf"));
                var firstError = job.Error;
                job.ResetForRun();
                job.AppendLog(hw ? Loc.T("Donanım kodlayıcısı başarısız oldu, işlemciyle yeniden deneniyor.") : Loc.T("Bir kez yeniden deneniyor."));
                if (firstError is not null) job.AppendLog(Loc.T("İlk denemenin hatası: ") + firstError);
                job.Status = JobStatus.Queued;
                await RunJobAsync(job, options, queueToken, forceCpu: hw).ConfigureAwait(false);
            }

            if (job.Status == JobStatus.Failed && options.OnError == ErrorPolicy.StopQueue) CancelQueue();
            _lastJobCanceled = job.Status is JobStatus.Canceled or JobStatus.Ready && !queueToken.IsCancellationRequested;
        }
        catch (Exception ex)
        {
            // RunJobAsync her şeyi kendi içinde yakalar; buraya düşen beklenmedik bir durumdur ve kuyruğu düşürmemelidir.
            job.Error = ex.Message;
            job.Status = JobStatus.Failed;
            job.AppendLog(Loc.T("Hata: ") + ex);
        }

        if (!job.IsFinished) return; // hiç başlamadan sıradan çıktı (Hazır'a döndü)
        try { JobFinished?.Invoke(job); }
        catch (Exception ex) { job.AppendLog(Loc.T("Bildirim hatası: ") + ex.Message); }
    }

    private async Task RunJobAsync(ConversionJob job, BatchOptions options, CancellationToken queueToken, bool forceCpu)
    {
        options = options.ForJob(job);
        using var jobCts = CancellationTokenSource.CreateLinkedTokenSource(queueToken);
        _jobCts[job.Id] = jobCts;
        var ct = jobCts.Token;
        var ffmpeg = _ffmpeg;
        ConcurrencyGate? gate = null;
        string? tempOutput = null;
        string? passLog = null;
        string? concatList = null;
        var started = false;

        try
        {
            MediaInfo media;
            EncodeSettings s;
            ResolvedEncoder? encoder;
            IReadOnlyList<string> warnings;
            while (true)
            {
                // Kapıya girmeden önce yalnızca tür (ekran kartı / işlemci) gerekir. Dosya henüz analiz edilmediyse
                // video içerdiği varsayılır; analiz kapıdan geçtikten sonra yapılır ki sıra, analizin ne kadar
                // sürdüğüne göre değil kuyruk sırasına göre belirlensin.
                var wanted = Prepare(job, job.Media, forceCpu).Encoder?.Resource == ResourceKind.Gpu ? GpuGate : CpuGate;
                await wanted.WaitAsync(ct, () => Priority(job)).ConfigureAwait(false);
                gate = wanted;
                await WaitWhilePausedAsync(ct).ConfigureAwait(false);
                job.Media ??= job.IsMerged
                    ? await ProbeMergedAsync(job.Parts, ct).ConfigureAwait(false)
                    : await _probe.ProbeAsync(job.SourcePath, ct).ConfigureAwait(false);
                media = job.Media;

                // Sırada beklerken ayarlar değiştirilebilir. Kodlayıcı türü de değiştiyse (ekran kartı ↔ işlemci)
                // yanlış kapıdan geçilmiş olur; yer bırakılıp doğru kapıda yeniden beklenir.
                (s, encoder, warnings) = Prepare(job, media, forceCpu);
                if ((encoder?.Resource == ResourceKind.Gpu ? GpuGate : CpuGate) == gate) break;
                gate.Release();
                gate = null;
            }
            foreach (var w in warnings) job.AppendLog(Loc.T("Uyarı: ") + w);
            job.EncoderUsed = encoder?.Name ?? s.Audio.Codec.ToString();

            if (s.Container == Container.Gif && !media.HasVideo)
                throw new InvalidOperationException(Loc.T("GIF için kaynakta video olmalı; bu dosyada yalnızca ses var."));
            // Parçalardan biri silinmiş ya da taşınmışsa ffmpeg bunu ancak o parçaya gelince, belki bir saat sonra fark eder.
            if (job.IsMerged && job.Parts.FirstOrDefault(p => !File.Exists(p)) is { } missing)
            {
                job.Error = Loc.T("Birleştirilecek dosya bulunamadı: ") + missing;
                job.SuggestedFix = Loc.T("Dosyayı yerine koyun ya da işi ayırıp eksik dosya olmadan yeniden birleştirin.");
                job.StartedAt = DateTime.Now;
                started = true;
                job.Status = JobStatus.Failed;
                return;
            }
            // Filigran dosyası yoksa ffmpeg anlaşılmaz bir filtre hatasıyla durur; 200 dosyalık kuyrukta
            // logosuz çıktı üretmek de istenmez. İş, nedeni açıkça söyleyerek durdurulur.
            if (s.Picture.Watermark.IsEnabled && encoder is not null && encoder.Name != "copy" && !File.Exists(s.Picture.Watermark.Path))
            {
                job.Error = Loc.T("Filigran resmi bulunamadı: ") + s.Picture.Watermark.Path;
                job.SuggestedFix = Loc.T("Görüntü ayarlarından filigran dosyasını yeniden seçin ya da filigranı kaldırın.");
                job.FixAction = FixAction.OpenSettings;
                job.StartedAt = DateTime.Now;
                started = true;
                job.Status = JobStatus.Failed;
                return;
            }

            started = true;
            job.Status = IsPaused ? JobStatus.Paused : JobStatus.Running;
            job.StartedAt = DateTime.Now;
            _running[job.Id] = job;

            // Arşiv küçültme: zaten verimli kodlanmış kaynak yeniden kodlanmaz.
            if (encoder is not null && encoder.Name != "copy" && ArchivePolicy.SkipReason(s, media, options) is { } alreadyEfficient)
            {
                job.Error = alreadyEfficient;
                job.AppendLog(alreadyEfficient);
                job.Status = JobStatus.Skipped;
                return;
            }

            // Küçülme denetimi yalnızca çıktı kaynakla aynı içeriği taşıyorsa anlamlıdır (kesme, hız, birleştirme yoksa).
            var mustShrink = options.KeepOnlyIfSmaller && ArchivePolicy.IsComparable(s, media);
            // Özet şimdi çıkarılır: "hedef kalite" araması bulduğu değeri ayarlara yazar.
            var signature = FileLedger.Signature(s, encoder?.Name);
            // Aynı ayarlarla daha önce kodlanıp yeterince küçülmeyen dosya için saatler bir kez daha harcanmaz.
            if (mustShrink && !job.IgnoreEarlierAttempt && Ledger.FindAttempt(job.SourcePath, signature) is { } earlier
                && (earlier.Predicted
                    ? ArchivePolicy.IsHopeless(media.SizeBytes, earlier.OutputBytes, options.MinSavingPercent)
                    : !ArchivePolicy.IsWorthKeeping(media.SizeBytes, earlier.OutputBytes, options.MinSavingPercent)))
            {
                job.Error = Loc.T("Bu dosya aynı ayarlarla daha önce denendi ve yeterince küçülmedi ({0} → yaklaşık {1}; en az %{2} isteniyor). Yeniden kodlanmadı, orijinal yerinde.",
                    FormatBytes(media.SizeBytes), FormatBytes(earlier.OutputBytes), options.MinSavingPercent);
                job.AppendLog(job.Error);
                job.AppendLog(Loc.T("Yine de denemek için satırı “Şimdi dönüştür” ile yeniden başlatın ya da ayarlarını değiştirin."));
                job.Status = JobStatus.Skipped;
                return;
            }

            // Çıktı yolu
            string? output;
            int counter;
            List<string> otherSources;
            lock (_sync)
            {
                counter = _counters.GetValueOrDefault(job.Id, 1);
                // Aynı kaynak kuyrukta iki kez olabilir (farklı ön ayarla); işin kendi kaynağı zaten ayrıca korunur.
                otherSources = _session.Where(j => j.Id != job.Id)
                    .SelectMany(j => j.IsMerged ? j.Parts : [j.SourcePath]).ToList();
            }
            lock (_reservedOutputs)
            {
                ReleaseReservation(job);
                output = OutputPathResolver.Resolve(new OutputRequest
                {
                    SourcePath = job.SourcePath,
                    SourceRoot = job.SourceRoot,
                    Preset = job.Preset,
                    Settings = s,
                    Media = media,
                    OtherParts = job.IsMerged ? job.Parts.Skip(1).ToList() : [],
                    OtherSources = otherSources,
                    Counter = counter
                }, options, reserved: _reservedOutputs);
                if (output is not null) _reservedByJob[job.Id] = output;
            }
            if (output is null)
            {
                job.Error = Loc.T("Aynı adlı çıktı zaten var; ayarlara göre atlandı.");
                job.Status = JobStatus.Skipped;
                return;
            }
            job.OutputPath = output;
            var outDir = Path.GetDirectoryName(output)!;
            Directory.CreateDirectory(outDir);

            if (options.CheckDiskSpace) EnsureDiskSpace(outDir, TargetSizeCalculator.EstimateBytes(s, media));

            var sidecar = !job.IsMerged && (s.Subtitles.IncludeSidecar || s.Subtitles.Mode == SubtitleMode.BurnIn) ? FindSidecar(job.SourcePath) : null;

            if (media.IsMerged)
            {
                job.AppendLog(media.Merge == MergeMode.Demuxer
                    ? Loc.T("{0} dosya aynı biçimde; liste dosyasıyla uç uca ekleniyor.", media.Parts.Count)
                    : Loc.T("{0} dosya farklı biçimde ({1}); ilk dosyanın boyutuna getirilip birleştiriliyor.", media.Parts.Count, media.MergeDifference));
                if (media.Merge == MergeMode.Demuxer)
                {
                    concatList = AppPaths.TempPath("ffbatch_" + job.Id.ToString("N") + "_liste.txt");
                    // BOM yazılmaz: liste ayrıştırıcısı ilk satırı tanımaz.
                    await File.WriteAllTextAsync(concatList, MergePlan.ListFile(media.Parts.Select(p => p.Path)), new System.Text.UTF8Encoding(false), ct).ConfigureAwait(false);
                }
            }

            CropRect? crop = null;
            if (s.Picture.AutoCrop && encoder is not null && encoder.Name != "copy")
            {
                job.Phase = Loc.T("Siyah bantlar aranıyor");
                crop = await Analyzers.DetectCropAsync(ffmpeg, media, ct, concatList).ConfigureAwait(false);
                if (crop is not null) job.AppendLog(Loc.T("Kırpma bulundu: {0}", crop.Filter));
            }

            LoudnormMeasurement? loud = null;
            if (s.Audio.Normalize && s.Audio.TwoPassNormalize && media.HasAudio)
            {
                job.Phase = Loc.T("Ses seviyesi ölçülüyor");
                loud = await Analyzers.MeasureLoudnessAsync(ffmpeg, media, s, ct, concatList).ConfigureAwait(false);
                job.AppendLog(loud is null ? Loc.T("Ses ölçümü yapılamadı; tek geçişli eşitleme kullanılacak.")
                                           : Loc.T("Ölçülen yükseklik: {0:0.0} LUFS, tepe {1:0.0} dBTP", loud.InputI, loud.InputTp));
            }

            if (s.Video.RateControl == RateControl.TargetQuality && encoder is not null && encoder.Name != "copy")
            {
                var predictedVideo = await FindQualityAsync(job, new BuildRequest
                {
                    Media = media,
                    Settings = s,
                    Encoder = encoder,
                    OutputPath = output,
                    Crop = crop,
                    SidecarSubtitle = sidecar,
                    ConcatList = concatList
                }, options, ct).ConfigureAwait(false);

                // Ölçülen örnekler, bulunan kaliteyle dosyanın ne kadar tutacağını da söyler. İstenen kazanç açık
                // farkla tutmuyorsa saatler sürecek kodlamaya hiç başlanmaz.
                if (mustShrink && predictedVideo is > 0)
                {
                    var predicted = predictedVideo.Value
                                    + (long)(TargetSizeCalculator.AudioKbpsTotal(s, media) * 125.0 * TargetSizeCalculator.EffectiveDuration(s, media).TotalSeconds);
                    if (ArchivePolicy.IsHopeless(media.SizeBytes, predicted, options.MinSavingPercent))
                    {
                        job.Error = Loc.T("Ölçüme göre bu kalitede dosya yaklaşık {0} tutacak (şimdi {1}); en az %{2} kazanç sağlanamıyor. Kodlanmadı, orijinal yerinde.",
                            FormatBytes(predicted), FormatBytes(media.SizeBytes), options.MinSavingPercent);
                        job.AppendLog(job.Error);
                        Ledger.RememberAttempt(job.SourcePath, signature, predicted, predicted: true);
                        job.Status = JobStatus.Skipped;
                        return;
                    }
                }
            }

            var twoPass = s.Video.TwoPass && s.Video.UsesBitrate && encoder?.Name is "libx264" or "libx265" or "libvpx-vp9";
            passLog = twoPass ? AppPaths.TempPath("ffbatch_" + job.Id.ToString("N")) : null;

            var ext = Path.GetExtension(output);
            tempOutput = Path.Combine(outDir, Path.GetFileNameWithoutExtension(output) + ".part" + ext);
            var duration = TargetSizeCalculator.EffectiveDuration(s, media);
            int[] passes = twoPass ? [1, 2] : [0];

            foreach (var pass in passes)
            {
                job.Phase = pass switch { 1 => Loc.T("1. geçiş (analiz)"), 2 => Loc.T("2. geçiş"), _ => null };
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
                    SidecarSubtitle = sidecar,
                    ConcatList = concatList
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
                    job.Error = Loc.T("FFmpeg 2 dakikadır yanıt vermiyordu ve durduruldu.");
                    job.SuggestedFix = Loc.T("Kodlayıcıyı ya da hız ayarını değiştirip yeniden deneyin.");
                    job.FixAction = FixAction.OpenSettings;
                    job.Status = JobStatus.Failed;
                    return;
                }
                if (result.ExitCode != 0)
                {
                    var explained = ErrorExplainer.Explain(result.StderrTail);
                    foreach (var l in result.StderrTail.TakeLast(15)) job.AppendLog(l);
                    job.Error = explained.Message;
                    job.SuggestedFix = explained.Fix;
                    job.FixAction = explained.Action;
                    job.Status = JobStatus.Failed;
                    return;
                }
            }

            job.Phase = null;
            // Orijinalin yerine yazılırken doğrulama kapatılamaz: bozuk bir çıktı için orijinal kenara çekilmez.
            var replacing = options.Destination == DestinationMode.ReplaceSource && !job.IsMerged;
            if (options.Verify || replacing)
            {
                job.Phase = Loc.T("Doğrulanıyor");
                var expectedAudio = TrackSelector.Audio(s, media).Count;
                // Kopyalamada kesim anahtar kareye yuvarlanır; süre birkaç saniye oynayabilir.
                var copyTrim = encoder?.Name == "copy" && (s.TrimStart is > 0 || s.TrimEnd is > 0);
                // Birleştirmede her ek yerinde ses ile görüntünün bitişi arasındaki fark kadar kayma birikebilir.
                TimeSpan? tolerance = copyTrim ? TimeSpan.FromSeconds(15)
                    : media.IsMerged ? TimeSpan.FromSeconds(1 + 0.5 * media.Parts.Count)
                    : null;
                var check = await _probe.VerifyAsync(tempOutput, duration, encoder is not null, expectedAudio, ct, tolerance).ConfigureAwait(false);
                job.AppendLog(check.Message);
                if (!check.Ok)
                {
                    job.Error = check.Message;
                    job.SuggestedFix = Loc.T("Günlüğü inceleyin; kaynak dosya bozuk olabilir.");
                    job.Status = JobStatus.Failed;
                    return;
                }
            }

            // Arşiv küçültme: yeterince küçülmeyen çıktı tutulmaz; kaynak olduğu gibi kalır.
            var encodedBytes = new FileInfo(tempOutput).Length;
            if (mustShrink && !ArchivePolicy.IsWorthKeeping(media.SizeBytes, encodedBytes, options.MinSavingPercent))
            {
                var saving = ArchivePolicy.SavingPercent(media.SizeBytes, encodedBytes);
                job.Error = saving > 0
                    ? Loc.T("Çıktı yalnızca %{0:0} küçük ({1} → {2}); en az %{3} isteniyordu. Çıktı silindi, orijinal yerinde.", saving, FormatBytes(media.SizeBytes), FormatBytes(encodedBytes), options.MinSavingPercent)
                    : Loc.T("Çıktı kaynaktan küçük değil ({0} → {1}). Çıktı silindi, orijinal yerinde.", FormatBytes(media.SizeBytes), FormatBytes(encodedBytes));
                job.AppendLog(job.Error);
                Ledger.RememberAttempt(job.SourcePath, signature, encodedBytes, predicted: false);
                job.Phase = null;
                job.Status = JobStatus.Skipped;
                return;   // .part dosyasını finally siler
            }

            // Tarihler kaynak kenara çekilmeden önce okunur.
            DateTime? created = null, written = null;
            if (options.PreserveFileDates)
            {
                try { created = File.GetCreationTime(job.SourcePath); written = File.GetLastWriteTime(job.SourcePath); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }

            var sourceHandled = false;
            if (replacing)
            {
                // Çıktı kaynağın adını alacaksa önce orijinal kenara çekilmelidir; çekilemiyorsa orijinale dokunulmaz.
                var sameFile = OutputPathResolver.PathEquals(output, job.SourcePath);
                var locked = !await WaitUntilClosedAsync(job, ct).ConfigureAwait(false);
                // Açık dosyayı geri dönüşüme göndermeyi denemek Windows'un hata penceresini açar ve kuyruk, biri
                // pencereyi kapatana kadar bekler.
                var aside = locked && options.Source == SourceAction.RecycleBin
                    ? (Ok: false, Message: Loc.T("Kaynak dosya taşınamadı: ") + Loc.T("Dosya başka bir programda açık."), MovedTo: (string?)null)
                    : SetAside(job.SourcePath, options, keepMeansRename: true);
                job.AppendLog(aside.Message);
                Ledger.RememberOwn(aside.MovedTo);
                (job.SourceMovedTo, job.SourceSetAside) = (aside.MovedTo, aside.Ok);
                if (!aside.Ok && sameFile)
                {
                    // Kodlama bitti ve doğrulandı: sonucu, yalnızca orijinal bir oynatıcıda açık diye silinmez.
                    var kept = KeepEncoded(job, tempOutput, output);
                    tempOutput = null;
                    job.Error = Loc.T("Orijinal dosya kenara alınamadığı için çıktı yerine konmadı: ") + aside.Message;
                    job.SuggestedFix = Loc.T("Kodlanmış dosya silinmedi, aynı klasörde şu adla duruyor: {0}. Orijinal de yerinde; onu açan programı kapatıp dosyaların adını elle değiştirebilirsiniz. Yeniden denerseniz video baştan kodlanır.", Path.GetFileName(kept));
                    job.AppendLog(job.SuggestedFix);
                    job.Status = JobStatus.Failed;
                    return;
                }
                sourceHandled = true;
                try { File.Move(tempOutput, output, overwrite: !sameFile && options.Conflict == ConflictPolicy.Overwrite); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Orijinal artık kenarda; kodlanmış dosya silinirse elde hiçbir şey kalmaz. Geçici adıyla da
                    // bırakılmaz: aynı iş yeniden denenirse o adın üzerine yazılır.
                    var kept = KeepEncoded(job, tempOutput, output);
                    tempOutput = null;
                    job.Error = Loc.T("Çıktı yerine konamadı ({0}). Kodlanmış dosya şu adla duruyor: {1}", ex.Message, kept);
                    job.SuggestedFix = aside.Message;
                    job.AppendLog(job.Error);
                    job.Status = JobStatus.Failed;
                    return;
                }
            }
            else File.Move(tempOutput, output, overwrite: options.Conflict == ConflictPolicy.Overwrite);
            tempOutput = null;

            if (created is not null && written is not null)
            {
                try
                {
                    File.SetCreationTime(output, created.Value);
                    File.SetLastWriteTime(output, written.Value);
                }
                // Çıktı hazır ve yerinde; tarihi yazılamadı diye (ağ sürücüsü, yetki) iş başarısız sayılmaz.
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            Ledger.RememberOwn(output);

            job.OutputSize = new FileInfo(output).Length;
            if (!sourceHandled) ApplySourceAction(job, options);
            job.Progress = 1;
            job.Remaining = TimeSpan.Zero;
            job.Phase = null;
            job.Status = JobStatus.Completed;
        }
        catch (OperationCanceledException)
        {
            // Hiç başlamamış iş "iptal edildi" sayılmaz; yeniden başlatılmaya hazır bekler.
            job.Phase = null;
            job.Status = started ? JobStatus.Canceled : JobStatus.Ready;
        }
        catch (Exception ex)
        {
            job.Error = ex.Message;
            job.Status = JobStatus.Failed;
            job.Phase = null;
            job.AppendLog(Loc.T("Hata: ") + ex);
        }
        finally
        {
            gate?.Release();
            if (started) job.FinishedAt = DateTime.Now;
            _jobCts.TryRemove(job.Id, out _);
            _processes.TryRemove(job.Id, out _);
            _running.TryRemove(job.Id, out _);
            if (job.Status != JobStatus.Completed) ReleaseReservation(job);
            if (tempOutput is not null) TryDelete(tempOutput);
            if (passLog is not null) CleanupPassLogs(passLog);
            if (concatList is not null) TryDelete(concatList);
        }
    }

    /// <summary>
    /// "Hedef kalite": istenen puanı tutturan kalite değerini örnek kodlamalarla arar ve <paramref name="request"/>'in
    /// ayarlarına yazar; asıl kodlama o değerle yapılır. Arama yapılamazsa (ffmpeg'de libvmaf yok, ölçüm başarısız)
    /// iş durmaz: nedeni günlüğe yazılır ve kullanıcının "kalite seviyesi" ile devam edilir.
    /// </summary>
    /// <returns>Bulunan kaliteyle görüntünün tutacağı tahmini bayt; arama yapılamadıysa null.</returns>
    private async Task<long?> FindQualityAsync(ConversionJob job, BuildRequest request, BatchOptions options, CancellationToken ct)
    {
        var s = request.Settings;
        if (QualityScale.For(request.Encoder) is not { } scale) return null;
        var fallback = Loc.T("“Kalite seviyesi”ndeki değer ({0} {1}) kullanılacak.", scale.Label, s.Video.Quality);

        if (QualityMetricFor(_catalog()) is not { } metric)
        {
            job.AppendLog(Loc.T("Uyarı: Bu FFmpeg derlemesinde VMAF ölçümü (libvmaf) yok; hedef kalite aranamıyor. ") + fallback
                          + Loc.T(" Ayarlar ekranındaki “FFmpeg'i indir” düğmesinin kurduğu derlemede bu ölçüm vardır."));
            return null;
        }
        var samples = QualitySearch.PlanSamples(s, request.Media);
        if (samples.Count == 0)
        {
            job.AppendLog(Loc.T("Uyarı: Videonun süresi bilinmediği için hedef kalite aranamıyor. ") + fallback);
            return null;
        }

        var ffmpeg = _ffmpeg;
        var workDir = AppPaths.TempPath("ffbatch_" + job.Id.ToString("N") + "_kalite");
        var sw = Stopwatch.StartNew();

        // Örnek kodlamaları ve ölçümler de asıl kodlama gibi yönetilir: duraklatılabilir, iptal edilebilir, takılırsa durdurulur.
        async Task<(int ExitCode, string Stderr)> Run(IReadOnlyList<string> args, CancellationToken token)
        {
            if (IsPaused && job.Status == JobStatus.Running) job.Status = JobStatus.Paused;
            await WaitWhilePausedAsync(token).ConfigureAwait(false);
            if (!IsPaused && job.Status == JobStatus.Paused) job.Status = JobStatus.Running;

            var stderr = new System.Text.StringBuilder();
            var result = await ProcessRunner.RunAsync(ffmpeg, ["-hide_banner", "-nostats", "-progress", "pipe:1", "-y", .. args], new ProcessRunOptions
            {
                LowPriority = options.Priority == ProcessPriorityMode.Low,
                StallTimeout = TimeSpan.FromMinutes(2),
                IsPaused = () => IsPaused,
                OnStarted = p =>
                {
                    _processes[job.Id] = p;
                    if (IsPaused) ProcessSuspender.Suspend(p);
                },
                OnStderr = line => { lock (stderr) stderr.AppendLine(line); }
            }, token).ConfigureAwait(false);
            _processes.TryRemove(job.Id, out _);
            if (result.Canceled) throw new OperationCanceledException(token);
            lock (stderr) return (result.Stalled ? -1 : result.ExitCode, stderr.ToString());
        }

        try
        {
            Directory.CreateDirectory(workDir);
            var target = s.Video.TargetVmaf;
            job.AppendLog(Loc.T("Hedef {0} {1:0.#}: videodan {2} örnek ({3:0} sn) farklı kalite değerleriyle denenecek.", metric.Name, target, samples.Count, samples.Sum(x => x.Duration)));

            var attempt = 0;
            var found = await QualitySearch.FindAsync(scale, target, s.Video.Quality, async (quality, token) =>
            {
                attempt++;
                job.Phase = Loc.T("Kalite aranıyor · {0}. deneme ({1} {2})", attempt, scale.Label, quality);
                var probe = await QualitySearch.ProbeAsync(request, samples, quality, metric, workDir, Run, token, line => job.AppendLog(line)).ConfigureAwait(false);
                if (probe is not null) job.AppendLog($"{scale.Label} {quality}: {metric.Name} {probe.Score:0.0}");
                return probe;
            }, ct).ConfigureAwait(false);

            if (found is null)
            {
                job.AppendLog(Loc.T("Uyarı: Kalite ölçülemedi. ") + fallback);
                return null;
            }

            s.Video.Quality = found.Quality;
            job.FoundQuality = found.Quality;
            job.EncoderUsed = $"{request.Encoder!.Name} · {scale.Label} {found.Quality}";
            var estimated = QualitySearch.EstimateVideoBytes(found, samples, s, request.Media);
            var megabytes = estimated / 1048576.0;
            job.AppendLog(found.Reached
                ? Loc.T("Seçilen kalite: {0} {1} ({2} {3:0.0}; {4} deneme, {5:0} sn). Görüntü yaklaşık {6:0.#} MB tutacak.", scale.Label, found.Quality, metric.Name, found.Score, found.Probes.Count, sw.Elapsed.TotalSeconds, megabytes)
                : Loc.T("Uyarı: Hedef {0} {1:0.#} değerine bu kodlayıcıyla ulaşılamadı; en yakın sonuç olan {2} {3} ({4} {5:0.0}) kullanılacak.", metric.Name, target, scale.Label, found.Quality, metric.Name, found.Score));
            return estimated;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            job.AppendLog(Loc.T("Uyarı: Kalite araması yarıda kaldı ({0}). ", ex.Message) + fallback);
            return null;
        }
        finally
        {
            job.Phase = null;
            try { if (Directory.Exists(workDir)) Directory.Delete(workDir, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>Birleştirilecek her parçayı analiz edip birleşik analizi üretir (arayüz bunu önceden yapmadıysa).</summary>
    private async Task<MediaInfo> ProbeMergedAsync(IReadOnlyList<string> parts, CancellationToken ct)
    {
        var infos = new List<MediaInfo>();
        foreach (var part in parts) infos.Add(await _probe.ProbeAsync(part, ct).ConfigureAwait(false));
        return MergePlan.Combine(infos);
    }

    private (EncodeSettings Settings, ResolvedEncoder? Encoder, IReadOnlyList<string> Warnings) Prepare(ConversionJob job, MediaInfo? media, bool forceCpu)
    {
        var normalized = SettingsNormalizer.Normalize(job.Settings, media);
        var s = normalized.Settings;
        if (forceCpu) s.Video.Backend = EncoderBackend.Cpu;
        var hasVideo = media?.HasVideo ?? true;
        var encoder = hasVideo ? _catalog().Resolve(s.Video.Codec, s.Video.Backend) : null;
        if (encoder is null && s.Video.Codec != VideoCodec.None && hasVideo)
            throw new InvalidOperationException(Loc.T("Uygun video kodlayıcısı bulunamadı."));
        return (s, encoder, normalized.Warnings);
    }

    private static void EnsureDiskSpace(string dir, long needed)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(dir));
            if (string.IsNullOrEmpty(root)) return;
            var drive = new DriveInfo(root);
            if (drive.IsReady && drive.AvailableFreeSpace < needed * 1.2)
                throw new IOException(Loc.T("{0} sürücüsünde yer yetmeyebilir: tahmini {1} MB gerekli, {2} MB boş.", drive.Name, needed / 1048576, drive.AvailableFreeSpace / 1048576));
        }
        catch (ArgumentException) { }
    }

    public static string? FindSidecar(string source)
    {
        var dir = Path.GetDirectoryName(source);
        if (dir is null) return null;
        var stem = Path.GetFileNameWithoutExtension(source);
        string[] extensions = [".srt", ".ass", ".ssa", ".vtt"];
        foreach (var ext in extensions)
        {
            var p = Path.Combine(dir, stem + ext);
            if (File.Exists(p)) return p;
        }
        // Dil ekli adlar: "Film.tr.srt", "Film.en.forced.srt"… Türkçe önce, sonra alfabetik.
        try
        {
            return Directory.EnumerateFiles(dir, "*")
                .Where(f => extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase)
                            && Path.GetFileName(f).StartsWith(stem + ".", StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => IsTurkish(Path.GetFileName(f)[(stem.Length + 1)..]) ? 0 : 1)
                .ThenBy(f => f, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }

        static bool IsTurkish(string suffix) =>
            suffix.StartsWith("tr.", StringComparison.OrdinalIgnoreCase) || suffix.StartsWith("tur.", StringComparison.OrdinalIgnoreCase)
            || suffix.StartsWith("turkish.", StringComparison.OrdinalIgnoreCase) || suffix.StartsWith("türkçe.", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Orijinal başka bir programda (oynatıcı, yedekleme, önizleme) açıksa kapanmasını bir süre bekler. İptal beklemeyi
    /// yalnızca bitirir: kodlama tamamlanmıştır, sonucu atılmaz.
    /// </summary>
    /// <returns>Dosya artık kullanılmıyor mu?</returns>
    private async Task<bool> WaitUntilClosedAsync(ConversionJob job, CancellationToken ct)
    {
        if (!IsLocked(job.SourcePath)) return true;
        job.Phase = Loc.T("Orijinal dosyanın kapanması bekleniyor");
        job.AppendLog(Loc.T("Orijinal dosya başka bir programda açık; kapanması bekleniyor."));
        try
        {
            for (var waited = Stopwatch.StartNew(); waited.Elapsed < LockedSourceWait;)
            {
                await Task.Delay(500, ct).ConfigureAwait(false);
                if (!IsLocked(job.SourcePath)) return true;
            }
        }
        catch (OperationCanceledException) { }
        finally { job.Phase = null; }
        return false;
    }

    private static bool IsLocked(string path)
    {
        try
        {
            using var _ = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
            return false;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException) { return false; }
        catch (IOException) { return true; }
    }

    /// <summary>
    /// Yerine konamayan kodlanmış dosyaya kalıcı ve boş bir ad verir (<c>film_2.mkv</c>) ve yerini işe yazar.
    /// Ad değiştirilemiyorsa dosya geçici adıyla kalır.
    /// </summary>
    private string KeepEncoded(ConversionJob job, string temp, string output)
    {
        string kept;
        lock (_reservedOutputs) kept = Unused(output, _reservedOutputs);
        try { File.Move(temp, kept); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { kept = temp; }
        Ledger.RememberOwn(kept);
        job.OutputPath = job.KeptOutput = kept;
        return kept;
    }

    private void ApplySourceAction(ConversionJob job, BatchOptions o)
    {
        if (o.Source == SourceAction.Keep) return;
        // Birleştirilmiş işte kaynak tek dosya değildir: bütün parçalar aynı işlemi görür.
        IEnumerable<string> sources = job.IsMerged ? job.Parts : [job.SourcePath];
        foreach (var source in sources)
        {
            var aside = SetAside(source, o, keepMeansRename: false);
            job.AppendLog(aside.Message);
            Ledger.RememberOwn(aside.MovedTo);
            if (!aside.Ok) continue;
            job.SourceSetAside = true;
            if (!job.IsMerged) job.SourceMovedTo = aside.MovedTo;
        }
    }

    /// <summary>
    /// Kaynak dosyayı ayara göre kenara çeker: arşiv klasörüne taşır ya da Geri Dönüşüm Kutusu'na gönderir.
    /// <paramref name="keepMeansRename"/> (orijinalin yerine yazılırken): "olduğu gibi bırak" seçiliyse dosya silinmez,
    /// aynı klasörde <c>ad.orijinal.uzantı</c> adını alır; böylece çıktı onun adını kullanabilir.
    /// Hiçbir durumda dosya kalıcı olarak silinmez.
    /// </summary>
    internal static (bool Ok, string Message, string? MovedTo) SetAside(string source, BatchOptions o, bool keepMeansRename)
    {
        try
        {
            switch (o.Source)
            {
                case SourceAction.MoveToArchive:
                    var archive = string.IsNullOrWhiteSpace(o.ArchiveFolder)
                        ? Path.Combine(Path.GetDirectoryName(source)!, Loc.T("Arşiv"))
                        : o.ArchiveFolder;
                    Directory.CreateDirectory(archive);
                    var target = Unused(Path.Combine(archive, Path.GetFileName(source)));
                    File.Move(source, target);
                    return (true, Loc.T("Kaynak arşive taşındı: ") + target, target);

                case SourceAction.RecycleBin when OperatingSystem.IsWindows():
                    Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(source,
                        Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                        Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                    return (true, Loc.T("Kaynak Geri Dönüşüm Kutusu'na gönderildi: ") + Path.GetFileName(source), null);

                case SourceAction.RecycleBin:
                    return (false, Loc.T("Geri Dönüşüm Kutusu yalnızca Windows'ta kullanılabilir."), null);

                default:
                    if (!keepMeansRename) return (true, "", null);
                    var renamed = Unused(Path.Combine(Path.GetDirectoryName(source)!,
                        Path.GetFileNameWithoutExtension(source) + Loc.T(".orijinal") + Path.GetExtension(source)));
                    File.Move(source, renamed);
                    return (true, Loc.T("Orijinal şu adla saklandı: ") + Path.GetFileName(renamed), renamed);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            return (false, Loc.T("Kaynak dosya taşınamadı: ") + ex.Message, null);
        }
    }

    /// <summary>Yol doluysa adın sonuna numara ekler (film.mkv → film_2.mkv); var olan dosyanın üzerine yazılmaz.</summary>
    /// <param name="reserved">Kuyruktaki işlere ayrılmış, henüz yazılmamış adlar; bunlar da dolu sayılır.</param>
    private static string Unused(string path, IReadOnlySet<string>? reserved = null)
    {
        bool Taken(string p) => File.Exists(p) || (reserved?.Contains(p) ?? false);
        if (!Taken(path)) return path;
        var dir = Path.GetDirectoryName(path)!;
        var name = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (var i = 2; i < 10_000; i++)
        {
            var numbered = Path.Combine(dir, $"{name}_{i}{ext}");
            if (!Taken(numbered)) return numbered;
        }
        return path;
    }

    private static string FormatBytes(long bytes)
    {
        var mb = bytes / 1048576.0;
        return mb >= 1024 ? (mb / 1024).ToString("0.0", Loc.Culture) + " GB" : mb.ToString(mb < 10 ? "0.0" : "0", Loc.Culture) + " MB";
    }

    private static void TryWriteReport(IReadOnlyList<ConversionJob> jobs)
    {
        try
        {
            var dir = jobs.Select(j => j.OutputPath).FirstOrDefault(p => p is not null) is { } first
                ? Path.GetDirectoryName(first)!
                : Path.GetDirectoryName(jobs[0].SourcePath)!;
            var path = Path.Combine(dir, $"{(Loc.IsTurkish ? "rapor" : "report")}_{DateTime.Now:yyyy-MM-dd_HH-mm}.csv");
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
