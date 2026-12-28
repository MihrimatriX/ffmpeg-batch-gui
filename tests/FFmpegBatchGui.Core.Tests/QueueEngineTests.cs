using FFmpegBatchGui.Core.Models;
using FFmpegBatchGui.Core.Presets;
using FFmpegBatchGui.Core.Probing;
using FFmpegBatchGui.Core.Processes;
using FFmpegBatchGui.Core.Queue;
using FFmpegBatchGui.Core.Transcoding;

namespace FFmpegBatchGui.Core.Tests;

public class PriorityGateTests
{
    [Fact]
    public async Task Next_slot_goes_to_the_lowest_priority_value_read_at_release_time()
    {
        var gate = new ConcurrencyGate(1);
        await gate.WaitAsync(CancellationToken.None);

        double b = 2, c = 3;
        var waitB = gate.WaitAsync(CancellationToken.None, () => b);
        var waitC = gate.WaitAsync(CancellationToken.None, () => c);
        Assert.Equal(2, gate.Waiting);

        c = 1; // kullanıcı C'yi B'nin önüne taşıdı
        gate.Release();
        await waitC.WaitAsync(TimeSpan.FromSeconds(1));
        Assert.False(waitB.IsCompleted);

        gate.Release();
        await waitB.WaitAsync(TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task Equal_priorities_are_first_come_first_served()
    {
        var gate = new ConcurrencyGate(1);
        await gate.WaitAsync(CancellationToken.None);
        var first = gate.WaitAsync(CancellationToken.None);
        var second = gate.WaitAsync(CancellationToken.None);
        gate.Release();
        await first.WaitAsync(TimeSpan.FromSeconds(1));
        Assert.False(second.IsCompleted);
    }

    [Fact]
    public async Task Already_canceled_token_never_queues()
    {
        var gate = new ConcurrencyGate(1);
        await gate.WaitAsync(CancellationToken.None);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => gate.WaitAsync(new CancellationToken(canceled: true)));
        Assert.Equal(0, gate.Waiting);
    }
}

public class HistoryStoreTests
{
    [Fact]
    public void Persists_newest_first_and_caps_the_log()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ffbatch-hist-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new HistoryStore(new JsonStore(dir));
            var first = new ConversionJob(Path.Combine(dir, "a.mp4"), BuiltInPresets.All[0]) { Status = JobStatus.Completed, OutputSize = 10 };
            for (var i = 0; i < HistoryStore.MaxLogLines + 25; i++) first.AppendLog("satır " + i);
            var second = new ConversionJob(Path.Combine(dir, "b.mp4"), BuiltInPresets.All[1]) { Status = JobStatus.Failed, Error = "olmadı" };
            store.Add(first);
            store.Add(second);

            var again = new HistoryStore(new JsonStore(dir)).Entries;
            Assert.Equal(2, again.Count);
            Assert.EndsWith("b.mp4", again[0].SourcePath);
            Assert.Equal(JobStatus.Failed, again[0].Status);
            Assert.Equal("olmadı", again[0].Error);
            Assert.Equal(HistoryStore.MaxLogLines, again[1].Log.Split(Environment.NewLine).Length);
            Assert.Contains("satır " + (HistoryStore.MaxLogLines + 24), again[1].Log);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Keeps_only_the_most_recent_entries_and_can_be_cleared()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ffbatch-hist-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new HistoryStore(new JsonStore(dir));
            var changes = 0;
            store.Changed += () => changes++;
            for (var i = 0; i < HistoryStore.MaxEntries + 5; i++)
                store.Add(new ConversionJob($"{i}.mp4", BuiltInPresets.All[0]) { Status = JobStatus.Completed });

            Assert.Equal(HistoryStore.MaxEntries, store.Entries.Count);
            Assert.Equal($"{HistoryStore.MaxEntries + 4}.mp4", store.Entries[0].SourcePath);
            store.Clear();
            Assert.Empty(new HistoryStore(new JsonStore(dir)).Entries);
            Assert.Equal(HistoryStore.MaxEntries + 6, changes);
        }
        finally { Directory.Delete(dir, true); }
    }
}

public class SidecarTests
{
    [Fact]
    public void Finds_language_tagged_subtitles_and_prefers_turkish()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ffbatch-sub-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var video = Path.Combine(dir, "Film.mkv");
            Assert.Null(BatchEngine.FindSidecar(video));

            File.WriteAllText(Path.Combine(dir, "Film.en.srt"), "");
            File.WriteAllText(Path.Combine(dir, "Filmin Devamı.srt"), ""); // başka bir videonun altyazısı
            Assert.Equal(Path.Combine(dir, "Film.en.srt"), BatchEngine.FindSidecar(video));

            File.WriteAllText(Path.Combine(dir, "Film.tr.forced.ass"), "");
            Assert.Equal(Path.Combine(dir, "Film.tr.forced.ass"), BatchEngine.FindSidecar(video));

            File.WriteAllText(Path.Combine(dir, "Film.srt"), "");
            Assert.Equal(Path.Combine(dir, "Film.srt"), BatchEngine.FindSidecar(video)); // tam ad her zaman önce
        }
        finally { Directory.Delete(dir, true); }
    }
}

/// <summary>Test klipleri bir kez üretilir; her test kendi çıktı klasörünü ve motorunu kullanır.</summary>
public sealed class QueueClips : IAsyncLifetime
{
    public string Dir { get; } = Path.Combine(Path.GetTempPath(), "ffbatch-q-" + Guid.NewGuid().ToString("N"));
    public FFmpegLocator Locator { get; } = new();
    public string Long { get; private set; } = "";
    public string Short { get; private set; } = "";
    public EncoderCatalog Catalog { get; private set; } = EncoderCatalog.SoftwareOnly;

    public async ValueTask InitializeAsync()
    {
        if (!Locator.IsAvailable) return;
        Directory.CreateDirectory(Dir);
        Long = Path.Combine(Dir, "uzun.mp4");
        Short = Path.Combine(Dir, "kısa.mp4");
        await Gen(["-f", "lavfi", "-i", "testsrc2=s=1280x720:r=30:d=90", "-c:v", "libx264", "-preset", "ultrafast", Long]);
        await Gen(["-f", "lavfi", "-i", "testsrc2=s=320x180:r=30:d=2", "-f", "lavfi", "-i", "sine=f=440:d=2", "-c:v", "libx264", "-preset", "ultrafast", "-c:a", "aac", "-shortest", Short]);
        Catalog = await EncoderCatalog.DetectAsync(Locator.FFmpeg!, CancellationToken.None);
    }

    public async Task Gen(string[] args)
    {
        var (code, _, err) = await ProcessRunner.CaptureAsync(Locator.FFmpeg!, ["-hide_banner", "-y", .. args], CancellationToken.None);
        Assert.True(code == 0, err);
    }

    public ValueTask DisposeAsync()
    {
        try { if (Directory.Exists(Dir)) Directory.Delete(Dir, true); } catch (IOException) { }
        return ValueTask.CompletedTask;
    }
}

/// <summary>Gerçek ffmpeg ile kuyruk davranışı: canlı ekleme, sıra değiştirme, tek işi durdurma, duraklatma.</summary>
public sealed class QueueEngineTests : IClassFixture<QueueClips>
{
    private readonly QueueClips _clips;
    private readonly string _dir;
    private readonly string _long;
    private readonly string _short;
    private readonly MediaProbe _probe;
    private readonly BatchEngine _engine;

    private static readonly Preset Fast = MakeFast();

    private static Preset MakeFast()
    {
        var p = BuiltInPresets.All.First(x => x.Id == "youtube-1080-h264").Clone("Hızlı");
        p.Tag = "hizli";
        p.Settings.Video.Backend = EncoderBackend.Cpu;
        p.Settings.Video.Speed = SpeedPreset.Fast;
        return p;
    }

    public QueueEngineTests(QueueClips clips)
    {
        _clips = clips;
        _dir = Path.Combine(clips.Dir, Guid.NewGuid().ToString("N")[..8]);
        _long = clips.Long;
        _short = clips.Short;
        _probe = new MediaProbe(clips.Locator);
        _engine = new BatchEngine(clips.Locator, _probe, () => clips.Catalog);
    }

    private Task Gen(string[] args) => _clips.Gen(args);

    private ConversionJob Job(string source, Preset preset, double position) =>
        new(source, preset) { Status = JobStatus.Ready, QueuePosition = position };

    /// <summary>Aynı kaynaktan birden çok iş: çıktılar çakışmasın diye her birine ayrı etiket.</summary>
    private ConversionJob ShortJob(string tag, double position)
    {
        var preset = Fast.Clone("Hızlı " + tag);
        preset.Tag = tag;
        return Job(_short, preset, position);
    }

    /// <summary>
    /// Sırayı meşgul eden uzun iş. Kaynağı gerçek hızında okur (<c>-re</c>): hemen ilerlemeye başlar, bir buçuk dakika
    /// sürer ve işlemciyi yormaz. Ağır bir kodlayıcıyla (yavaş HEVC) dolu bir makinede ilk kare 60 saniyede gelmiyordu.
    /// </summary>
    private ConversionJob LongJob(double position)
    {
        var job = Job(_long, Fast, position);
        job.Settings.Custom.InputArgs = "-re";
        job.Settings.Picture.MaxHeight = 240;
        return job;
    }

    private static async Task Until(Func<bool> condition, int seconds = 60)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (!condition() && DateTime.UtcNow < deadline) await Task.Delay(50);
        Assert.True(condition(), "Beklenen duruma zamanında ulaşılamadı.");
    }

    private BatchOptions Options(int cpu = 1) => new() { Destination = DestinationMode.SingleFolder, OutputRoot = Path.Combine(_dir, "çıktı"), CpuParallel = cpu };

    [FactIfFFmpeg]
    public async Task Job_added_while_running_joins_the_same_run()
    {
        var first = LongJob(1);
        var finished = new List<ConversionJob>();
        _engine.JobFinished += j => { lock (finished) finished.Add(j); };

        Assert.False(_engine.TryEnqueue(ShortJob("erken", 0))); // kuyruk çalışmıyor
        var run = _engine.RunAsync([first], Options());
        await Until(() => first.Status == JobStatus.Running && first.Progress > 0);

        var late = ShortJob("gec", 2);
        Assert.True(_engine.TryEnqueue(late));
        Assert.Equal(JobStatus.Queued, late.Status);
        Assert.True(_engine.TryEnqueue(late)); // zaten sırada: yeniden eklenmez ama hata da değildir

        _engine.CancelJob(first); // uzun işi beklemeyelim
        var summary = await run;

        Assert.Equal(JobStatus.Canceled, first.Status);
        Assert.True(late.Status == JobStatus.Completed, late.Error + "\n" + late.LogText);
        Assert.Equal(1, summary.Completed);
        Assert.Equal(1, summary.Canceled);
        Assert.True(File.Exists(late.OutputPath));
        Assert.Equal(2, finished.Count);
        Assert.False(_engine.IsRunning);
        Assert.False(_engine.TryEnqueue(ShortJob("bitti", 3)));
    }

    [FactIfFFmpeg]
    public async Task Waiting_jobs_follow_queue_position_even_when_it_changes_mid_run()
    {
        var blocker = LongJob(0);
        var a = ShortJob("a", 1);
        var b = ShortJob("b", 2);
        var c = ShortJob("c", 3);

        var run = _engine.RunAsync([blocker, a, b, c], Options());
        await Until(() => blocker.Status == JobStatus.Running && _engine.CpuGate.Waiting == 3);

        c.QueuePosition = 0.5; // C en öne alındı
        _engine.CancelJob(blocker);
        await run;

        foreach (var j in new[] { a, b, c }) Assert.True(j.Status == JobStatus.Completed, j.Error + "\n" + j.LogText);
        Assert.True(c.StartedAt <= a.StartedAt, "Öne alınan iş ilk başlamalıydı.");
        Assert.True(a.StartedAt <= b.StartedAt);
    }

    [FactIfFFmpeg]
    public async Task Canceling_a_waiting_job_returns_it_to_ready_and_the_rest_continue()
    {
        var blocker = LongJob(0);
        var waiting = ShortJob("bekleyen", 1);
        var other = ShortJob("diger", 2);
        var finished = new List<ConversionJob>();
        _engine.JobFinished += j => { lock (finished) finished.Add(j); };

        var run = _engine.RunAsync([blocker, waiting, other], Options());
        await Until(() => blocker.Status == JobStatus.Running && _engine.CpuGate.Waiting == 2);

        _engine.CancelJob(waiting);
        await Until(() => waiting.Status == JobStatus.Ready);
        _engine.CancelJob(blocker);
        var summary = await run;

        Assert.Equal(JobStatus.Ready, waiting.Status);
        Assert.Null(waiting.FinishedAt);
        Assert.True(other.Status == JobStatus.Completed, other.Error + "\n" + other.LogText);
        Assert.DoesNotContain(waiting, finished);
        Assert.Equal(1, summary.Canceled); // yalnızca gerçekten başlamış olan
    }

    [FactIfFFmpeg]
    public async Task Stopping_the_queue_leaves_no_partial_files_and_unstarted_jobs_stay_ready()
    {
        var blocker = LongJob(0);
        var waiting = ShortJob("bekleyen", 1);
        var run = _engine.RunAsync([blocker, waiting], Options());
        await Until(() => blocker.Status == JobStatus.Running && blocker.Progress > 0);

        _engine.CancelAll();
        await run;

        Assert.Equal(JobStatus.Canceled, blocker.Status);
        Assert.Equal(JobStatus.Ready, waiting.Status);
        var outDir = Path.Combine(_dir, "çıktı");
        Assert.Empty(Directory.Exists(outDir) ? Directory.GetFiles(outDir) : []);
    }

    [FactIfFFmpeg]
    public async Task Counter_in_the_file_name_follows_the_list()
    {
        var options = Options(cpu: 2);
        options.NameTemplate = "Bölüm {sayaç:000}";
        var jobs = Enumerable.Range(0, 3).Select(i => ShortJob("s" + i, i)).ToArray();
        await _engine.RunAsync(jobs, options);

        foreach (var j in jobs) Assert.True(j.Status == JobStatus.Completed, j.Error + "\n" + j.LogText);
        Assert.Equal(["Bölüm 001", "Bölüm 002", "Bölüm 003"], jobs.Select(j => Path.GetFileNameWithoutExtension(j.OutputPath)));
    }

    [FactIfFFmpeg]
    public async Task Retried_job_keeps_its_own_output_name()
    {
        // İlk deneme çıktı adı ayrıldıktan sonra başarısız olur; ikincisi aynı adı kullanabilmeli. "Atla" seçiliyken
        // işin kendi ayırdığı ad "zaten var" sayılırsa yeniden deneme sessizce atlanır.
        var options = Options();
        options.OnError = ErrorPolicy.RetryOnce;
        options.Conflict = ConflictPolicy.Skip;
        var job = ShortJob("tekrar", 0);
        job.Settings.Custom.OutputArgs = "-olmayan_secenek 1";
        job.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ConversionJob.Status) && job.Status == JobStatus.Failed) job.Settings.Custom.OutputArgs = "";
        };
        await _engine.RunAsync([job], options);

        Assert.True(job.Status == JobStatus.Completed, job.Error + "\n" + job.LogText);
        Assert.EndsWith("_tekrar.mp4", job.OutputPath);
    }

    [FactIfFFmpeg]
    public async Task Watched_folder_does_not_convert_its_own_output_again()
    {
        var folder = Path.Combine(_dir, "izlenen");
        Directory.CreateDirectory(folder);
        var options = new BatchOptions { Source = SourceAction.MoveToArchive }; // çıktı ve arşiv izlenen klasörün altında
        var seen = new List<string>();
        using var watch = new WatchFolderService(TimeSpan.FromMilliseconds(200), _engine.IsOwnFile);
        watch.FileReady += (path, _) => { lock (seen) seen.Add(path); };
        watch.Apply([new WatchFolderRule { Folder = folder }]);

        var source = Path.Combine(folder, "yeni.mp4");
        File.Copy(_short, source);
        await Until(() => { lock (seen) return seen.Count == 1; });

        var job = Job(source, Fast, 0);
        await _engine.RunAsync([job], options);
        Assert.True(job.Status == JobStatus.Completed, job.Error + "\n" + job.LogText);
        Assert.StartsWith(folder, job.OutputPath);
        Assert.True(_engine.IsOwnFile(job.OutputPath!));

        await Task.Delay(3500);
        lock (seen) Assert.Equal([source], seen);

        // Aynı adın üzerine kullanıcı başka bir dosya koyarsa o artık uygulamanın dosyası değildir.
        await File.AppendAllTextAsync(job.OutputPath!, "x");
        Assert.False(_engine.IsOwnFile(job.OutputPath!));
    }

    [FactIfFFmpeg]
    public async Task Pause_freezes_progress_and_holds_back_waiting_jobs_until_resumed()
    {
        var running = LongJob(0);
        var waiting = ShortJob("bekleyen", 1);
        var run = _engine.RunAsync([running, waiting], Options());
        await Until(() => running.Status == JobStatus.Running && running.Progress > 0);

        _engine.PauseAll();
        Assert.True(_engine.IsPaused);
        Assert.Equal(JobStatus.Paused, running.Status);
        await Task.Delay(700); // boruda kalan son ilerleme satırları okunsun
        var frozen = running.Progress;
        await Task.Delay(1500);
        Assert.Equal(frozen, running.Progress);

        // Duraklatılmışken çalışan iş iptal edilirse yer boşalır ama bekleyen iş başlamamalı
        _engine.CancelJob(running);
        await Until(() => running.Status == JobStatus.Canceled);
        await Task.Delay(500);
        Assert.Equal(JobStatus.Queued, waiting.Status);

        _engine.ResumeAll();
        await run;
        Assert.True(waiting.Status == JobStatus.Completed, waiting.Error + "\n" + waiting.LogText);
    }

    [FactIfFFmpeg]
    public async Task Settings_changed_while_waiting_are_used_when_the_job_starts()
    {
        var blocker = LongJob(0);
        var waiting = ShortJob("degisen", 1);
        var run = _engine.RunAsync([blocker, waiting], Options());
        await Until(() => blocker.Status == JobStatus.Running && _engine.CpuGate.Waiting == 1);

        waiting.Settings.Container = Container.Mkv;
        waiting.Settings.Video.Codec = VideoCodec.Hevc;
        _engine.CancelJob(blocker);
        await run;

        Assert.True(waiting.Status == JobStatus.Completed, waiting.Error + "\n" + waiting.LogText);
        Assert.EndsWith(".mkv", waiting.OutputPath);
        Assert.Equal("hevc", (await _probe.ProbeAsync(waiting.OutputPath!, CancellationToken.None)).PrimaryVideo!.Codec);
    }

    [FactIfFFmpeg]
    public async Task Burns_in_a_sidecar_whose_path_has_an_apostrophe_and_brackets_while_trimming()
    {
        var folder = Path.Combine(_dir, "Ali'nin [4K] Videoları, 2026");
        Directory.CreateDirectory(folder);
        var clip = Path.Combine(folder, "klip.mp4");
        await Gen(["-f", "lavfi", "-i", "testsrc2=s=320x180:r=30:d=6", "-c:v", "libx264", "-preset", "ultrafast", clip]);
        await File.WriteAllTextAsync(Path.ChangeExtension(clip, ".srt"), "1\n00:00:02,500 --> 00:00:05,000\nMerhaba\n");

        var job = Job(clip, Fast, 0);
        job.Settings.Subtitles.Mode = SubtitleMode.BurnIn;
        job.Settings.TrimStart = 2;
        job.Settings.TrimEnd = 5;
        await _engine.RunAsync([job], Options());

        Assert.True(job.Status == JobStatus.Completed, job.Error + "\n" + job.LogText);
        Assert.Contains("setpts=PTS+2/TB,subtitles=", job.Command);
        var info = await _probe.ProbeAsync(job.OutputPath!, CancellationToken.None);
        Assert.InRange(info.Duration.TotalSeconds, 2.8, 3.3);
    }

    [FactIfFFmpeg]
    public async Task Tune_and_profile_left_over_from_another_codec_do_not_break_the_encode()
    {
        // "film" x265'te yok, "high" HEVC profili değil: ikisi de ayıklanmasa ffmpeg başlamadan düşer.
        var job = ShortJob("hevc", 0);
        job.Settings.Container = Container.Mkv;
        job.Settings.Video.Codec = VideoCodec.Hevc;
        job.Settings.Video.Tune = "film";
        job.Settings.Video.Profile = "high";
        await _engine.RunAsync([job], Options());
        Assert.True(job.Status == JobStatus.Completed, job.Error + "\n" + job.LogText);
        Assert.Contains("Uyarı:", job.LogText);
    }
}
