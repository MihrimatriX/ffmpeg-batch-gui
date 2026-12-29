using FFmpegBatchGui.Core.Models;
using FFmpegBatchGui.Core.Presets;
using FFmpegBatchGui.Core.Probing;
using FFmpegBatchGui.Core.Processes;
using FFmpegBatchGui.Core.Queue;
using FFmpegBatchGui.Core.Transcoding;

namespace FFmpegBatchGui.Core.Tests;

/// <summary>
/// Dosya birleştirme gerçek ffmpeg ile uçtan uca: aynı biçimli parçalar kopyalanarak, farklı biçimli olanlar
/// (yatay MP4, dikey WebM, sessiz 720p) ortak tuvale getirilerek eklenir ve çıktı ffprobe ile ölçülür.
/// PATH'te ffmpeg yoksa atlanır.
/// </summary>
public sealed class MergeIntegrationTests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ffbatch-mg-" + Guid.NewGuid().ToString("N"));
    private readonly FFmpegLocator _locator = new();
    private string _a = "", _b = "", _vertical = "", _silent = "", _mp3 = "", _flac = "";

    public async ValueTask InitializeAsync()
    {
        if (!_locator.IsAvailable) return;
        Directory.CreateDirectory(_dir);

        // Aynı biçimde iki parça (kameranın böldüğü kayıt gibi). Adlarda kesme işareti ve Türkçe karakter: liste dosyasındaki kaçış sınanır.
        _a = Path.Combine(_dir, "Ali'nin kaydı 1.mp4");
        _b = Path.Combine(_dir, "Ali'nin kaydı 2.mp4");
        await Gen(["-f", "lavfi", "-i", "testsrc2=s=640x360:r=30:d=3", "-f", "lavfi", "-i", "sine=f=440:d=3:sample_rate=48000",
                   "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", "-c:a", "aac", "-ac", "2", _a]);
        await Gen(["-f", "lavfi", "-i", "testsrc2=s=640x360:r=30:d=2", "-f", "lavfi", "-i", "sine=f=880:d=2:sample_rate=48000",
                   "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", "-c:a", "aac", "-ac", "2", _b]);

        // Bambaşka bir parça: dikey, 24 fps, VP9 + tek kanallı Opus
        _vertical = Path.Combine(_dir, "dikey.webm");
        await Gen(["-f", "lavfi", "-i", "testsrc2=s=360x640:r=24:d=2", "-f", "lavfi", "-i", "sine=f=660:d=2",
                   "-c:v", "libvpx-vp9", "-deadline", "realtime", "-cpu-used", "8", "-c:a", "libopus", "-ac", "1", _vertical]);
        // Sesi olmayan, daha büyük bir parça
        _silent = Path.Combine(_dir, "sessiz.mp4");
        await Gen(["-f", "lavfi", "-i", "testsrc=s=1280x720:r=25:d=2", "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", _silent]);

        _mp3 = Path.Combine(_dir, "1.mp3");
        _flac = Path.Combine(_dir, "2.flac");
        await Gen(["-f", "lavfi", "-i", "sine=f=440:d=3:sample_rate=44100", "-ac", "2", "-c:a", "libmp3lame", "-b:a", "128k", _mp3]);
        await Gen(["-f", "lavfi", "-i", "sine=f=880:d=2:sample_rate=48000", "-ac", "1", "-c:a", "flac", _flac]);
    }

    private async Task Gen(string[] args)
    {
        var (code, _, err) = await ProcessRunner.CaptureAsync(_locator.FFmpeg!, ["-hide_banner", "-y", .. args], CancellationToken.None);
        Assert.True(code == 0, err);
    }

    public ValueTask DisposeAsync()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch (IOException) { }
        return ValueTask.CompletedTask;
    }

    private async Task<(BatchEngine Engine, MediaProbe Probe)> CreateEngine()
    {
        var probe = new MediaProbe(_locator);
        var catalog = await EncoderCatalog.DetectAsync(_locator.FFmpeg!, CancellationToken.None);
        return (new BatchEngine(_locator, probe, () => catalog), probe);
    }

    private static ConversionJob Job(string tag, string[] parts, Action<EncodeSettings>? configure = null, string presetId = "youtube-1080-h264")
    {
        var preset = BuiltInPresets.All.First(p => p.Id == presetId).Clone(tag);
        preset.Tag = tag;
        preset.Settings.Video.Backend = EncoderBackend.Cpu;
        preset.Settings.Video.Speed = SpeedPreset.Fast;
        configure?.Invoke(preset.Settings);
        // Analiz verilmedi: motor parçaları kendisi okuyup birleşik analizi üretmeli
        return new ConversionJob(parts, preset) { Status = JobStatus.Ready };
    }

    private BatchOptions Options => new() { Destination = DestinationMode.SingleFolder, OutputRoot = Path.Combine(_dir, "Çıktı"), NameTemplate = "{ad}_{önayar}", CpuParallel = 3 };

    private static void AssertCompleted(ConversionJob j) =>
        Assert.True(j.Status == JobStatus.Completed, $"{j.Preset.Name}: {j.Status} {j.Error}\n{j.LogText}");

    [FactIfFFmpeg]
    public async Task Same_format_parts_are_joined_without_re_encoding_and_with_measured_loudness()
    {
        var (engine, probe) = await CreateEngine();
        var copy = Job("kopya", [_a, _b], presetId: "remux-mp4");
        var loud = Job("esit", [_a, _b], s => { s.Audio.Normalize = true; s.Picture.MaxHeight = 240; s.TrimStart = 2; s.TrimEnd = 4.5; });

        await engine.RunAsync([copy, loud], Options);

        AssertCompleted(copy);
        Assert.Equal("Ali'nin kaydı 1_birlesik_kopya.mp4", Path.GetFileName(copy.OutputPath));
        var c = await probe.ProbeAsync(copy.OutputPath!, CancellationToken.None);
        Assert.Equal(5, c.Duration.TotalSeconds, 0.3);
        Assert.Equal("h264", c.PrimaryVideo!.Codec);
        Assert.Equal((640, 360), (c.PrimaryVideo.Width, c.PrimaryVideo.Height));
        Assert.Equal("aac", Assert.Single(c.Audio).Codec);
        // Komut satır satır yazılır; tek satıra indirilip bakılır
        Assert.Contains("-f concat -safe 0 -i", copy.Command.Replace("\n  ", " "));
        Assert.Contains("-c:v copy", copy.Command);
        Assert.Contains("2 dosya aynı biçimde", copy.LogText);
        Assert.Equal(MergeMode.Demuxer, copy.Media!.Merge);
        // Liste dosyası iş bitince silinir
        Assert.Empty(Directory.Exists(AppPaths.Temp) ? Directory.GetFiles(AppPaths.Temp, $"ffbatch_{copy.Id:N}*") : []);

        // Kesim iki parçanın ek yerinden geçer; ses ölçümü de birleşmiş bütün üzerinden yapılır
        AssertCompleted(loud);
        var l = await probe.ProbeAsync(loud.OutputPath!, CancellationToken.None);
        Assert.Equal(2.5, l.Duration.TotalSeconds, 0.3);
        Assert.Equal(240, l.PrimaryVideo!.Height);
        Assert.Contains("measured_I", loud.Command);
    }

    [FactIfFFmpeg]
    public async Task Different_parts_are_brought_to_one_canvas_and_joined()
    {
        var (engine, probe) = await CreateEngine();
        var mixed = Job("karisik", [_a, _vertical, _silent]);
        var edited = Job("duzenli", [_silent, _a, _vertical], s =>
        {
            s.TrimStart = 1.5; s.TrimEnd = 6;   // sessiz parçanın içinden başlar, dikey klibin içinde biter
            s.Picture.MaxHeight = 360;
            s.FadeIn = 0.5; s.FadeOut = 0.5;
            s.Audio.GainDb = -3;
            s.Video.RateControl = RateControl.TargetSize; s.Video.TargetSizeMb = 1; s.Video.TwoPass = true;
        });
        var remux = Job("kopyalanamaz", [_a, _silent], presetId: "remux-mp4");

        await engine.RunAsync([mixed, edited, remux], Options);

        AssertCompleted(mixed);
        Assert.Equal(MergeMode.Filter, mixed.Media!.Merge);
        var m = await probe.ProbeAsync(mixed.OutputPath!, CancellationToken.None);
        Assert.Equal(7, m.Duration.TotalSeconds, 0.4);
        Assert.Equal((640, 360), (m.PrimaryVideo!.Width, m.PrimaryVideo.Height));   // ilk dosyanın boyutu
        Assert.Equal(30, m.PrimaryVideo.FrameRate, 0.1);
        Assert.Equal(2, Assert.Single(m.Audio).Channels);
        Assert.Contains("-filter_complex", mixed.Command);
        Assert.Contains("anullsrc", mixed.Command);
        Assert.Contains("3 dosya farklı biçimde", mixed.LogText);

        AssertCompleted(edited);
        var e = await probe.ProbeAsync(edited.OutputPath!, CancellationToken.None);
        Assert.Equal(4.5, e.Duration.TotalSeconds, 0.4);
        Assert.Equal((640, 360), (e.PrimaryVideo!.Width, e.PrimaryVideo.Height));   // 1280×720 tuval, 360p'ye indirildi
        Assert.Equal(25, e.PrimaryVideo.FrameRate, 0.1);
        Assert.Contains("trim=start=1.5", edited.Command);
        Assert.Contains("-pass:v 2", edited.Command);

        // Kopyalama istenmişti ama parçalar farklı: uyarıyla yeniden kodlanır, iş yine de biter
        AssertCompleted(remux);
        var r = await probe.ProbeAsync(remux.OutputPath!, CancellationToken.None);
        Assert.Equal(5, r.Duration.TotalSeconds, 0.4);
        Assert.Contains("kopyalanarak birleştirilemez", remux.LogText);
        Assert.Contains("-c:v libx264", remux.Command);
    }

    [FactIfFFmpeg]
    public async Task Songs_are_joined_and_sources_follow_the_source_action()
    {
        var (engine, probe) = await CreateEngine();
        var album = Job("album", [_mp3, _flac], presetId: "audio-mp3");
        var options = Options;
        options.Source = SourceAction.MoveToArchive;
        options.ArchiveFolder = Path.Combine(_dir, "Arşiv");

        await engine.RunAsync([album], options);

        AssertCompleted(album);
        var a = await probe.ProbeAsync(album.OutputPath!, CancellationToken.None);
        Assert.False(a.HasVideo);
        Assert.Equal(5, a.Duration.TotalSeconds, 0.3);
        Assert.Equal("mp3", Assert.Single(a.Audio).Codec);
        // Arşive taşıma bütün parçalara uygulanır
        Assert.False(File.Exists(_mp3));
        Assert.False(File.Exists(_flac));
        Assert.True(File.Exists(Path.Combine(options.ArchiveFolder, "1.mp3")));
        Assert.True(File.Exists(Path.Combine(options.ArchiveFolder, "2.flac")));
    }

    [FactIfFFmpeg]
    public async Task A_missing_part_stops_the_job_before_ffmpeg_starts()
    {
        var (engine, _) = await CreateEngine();
        var probe = new MediaProbe(_locator);
        var job = Job("eksik", [_a, _b]);
        job.Media = MergePlan.Combine([await probe.ProbeAsync(_a, CancellationToken.None), await probe.ProbeAsync(_b, CancellationToken.None)]);
        var moved = Path.Combine(_dir, "taşındı.mp4");
        File.Move(_b, moved);

        await engine.RunAsync([job], Options);

        Assert.Equal(JobStatus.Failed, job.Status);
        Assert.Contains("Birleştirilecek dosya bulunamadı", job.Error);
        Assert.Contains("kaydı 2.mp4", job.Error);
        Assert.Equal("", job.Command);
    }
}
