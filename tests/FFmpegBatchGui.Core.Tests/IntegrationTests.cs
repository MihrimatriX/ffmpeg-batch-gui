using System.Runtime.CompilerServices;
using FFmpegBatchGui.Core.Models;
using FFmpegBatchGui.Core.Presets;
using FFmpegBatchGui.Core.Probing;
using FFmpegBatchGui.Core.Processes;
using FFmpegBatchGui.Core.Queue;
using FFmpegBatchGui.Core.Transcoding;

namespace FFmpegBatchGui.Core.Tests;

/// <summary>PATH'te ffmpeg yoksa atlanır.</summary>
public sealed class FactIfFFmpegAttribute : FactAttribute
{
    public FactIfFFmpegAttribute([CallerFilePath] string? file = null, [CallerLineNumber] int line = -1) : base(file, line)
    {
        if (!new FFmpegLocator().IsAvailable) Skip = "ffmpeg/ffprobe PATH'te bulunamadı";
    }
}

/// <summary>Gerçek ffmpeg ile uçtan uca: test videosu üretir, ön ayarlarla kuyruğu çalıştırır, çıktıyı doğrular.</summary>
public sealed class IntegrationTests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ffbatch-it-" + Guid.NewGuid().ToString("N"));
    private readonly FFmpegLocator _locator = new();
    private string _clip = "";
    private string _letterbox = "";

    public async ValueTask InitializeAsync()
    {
        if (!_locator.IsAvailable) return;
        Directory.CreateDirectory(Path.Combine(_dir, "Kaynak", "Alt Klasör"));
        _clip = Path.Combine(_dir, "Kaynak", "Alt Klasör", "Test Klibi ğüş.mkv");
        await Gen(["-f", "lavfi", "-i", "testsrc2=s=640x360:r=30:d=4", "-f", "lavfi", "-i", "sine=f=440:d=4:sample_rate=48000",
                   "-ac", "2", "-c:v", "libx264", "-preset", "ultrafast", "-c:a", "aac", "-shortest", _clip]);
        await File.WriteAllTextAsync(Path.ChangeExtension(_clip, ".srt"), "1\n00:00:00,500 --> 00:00:03,000\nMerhaba dünya\n");

        _letterbox = Path.Combine(_dir, "Kaynak", "bantli.mp4");
        await Gen(["-f", "lavfi", "-i", "testsrc2=s=640x270:r=30:d=4", "-vf", "pad=640:360:0:45:black",
                   "-c:v", "libx264", "-preset", "ultrafast", "-an", _letterbox]);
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

    [FactIfFFmpeg]
    public async Task Runs_many_presets_and_verifies_outputs()
    {
        var (engine, probe) = await CreateEngine();
        string[] ids = ["youtube-1080-h264", "discord-10mb", "web-vp9", "audio-mp3", "remux-mp4", "prores-422-hq", "archive-hevc-10", "podcast-opus"];
        var jobs = new List<ConversionJob>();
        foreach (var id in ids)
        {
            var job = new ConversionJob(_clip, BuiltInPresets.All.First(p => p.Id == id), Path.Combine(_dir, "Kaynak"));
            job.Media = await probe.ProbeAsync(_clip, CancellationToken.None);
            job.Status = JobStatus.Ready;
            jobs.Add(job);
        }
        jobs[0].Settings.Audio.Normalize = true; // iki geçişli loudnorm
        jobs[0].Settings.Subtitles.Mode = SubtitleMode.BurnIn; // yanındaki .srt'yi yak
        // Ubuntu 24.04'ün x264 paketi (0.164) bu sanal ortamda ikinci geçişte çöküyor (MV out of thread range);
        // x264 iki geçiş yolu birim testlerinde doğrulanıyor, burada tek geçiş + hedef bit hızı denenir.
        jobs[1].Settings.Video.TwoPass = false;

        // İki geçişli hedef boyut: VP9
        var vp9 = BuiltInPresets.All.First(p => p.Id == "web-vp9").Clone("VP9 hedef boyut");
        vp9.Tag = "vp9hedef";
        vp9.Settings.Video.RateControl = RateControl.TargetSize;
        vp9.Settings.Video.TargetSizeMb = 1;
        vp9.Settings.Video.TwoPass = true;
        var vp9Job = new ConversionJob(_clip, vp9, Path.Combine(_dir, "Kaynak")) { Status = JobStatus.Ready };
        jobs.Add(vp9Job);

        var options = new BatchOptions
        {
            Destination = DestinationMode.MirrorStructure,
            OutputRoot = Path.Combine(_dir, "Çıktı"),
            TransliterateTurkish = true,
            CpuParallel = 3,
            WriteReport = true
        };
        var summary = await engine.RunAsync(jobs, options);

        foreach (var j in jobs)
            Assert.True(j.Status == JobStatus.Completed, $"{j.Preset.Name}: {j.Status} {j.Error}\n{j.LogText}");
        Assert.Equal(ids.Length + 1, summary.Completed);
        Assert.Contains("-pass:v 2", vp9Job.Command);
        Assert.True(new FileInfo(vp9Job.OutputPath!).Length < 1.05 * 1024 * 1024);

        var h264 = jobs[0].OutputPath!;
        Assert.Equal(Path.Combine(_dir, "Çıktı", "Alt Klasor", "Test Klibi gus_youtube.mp4"), h264);
        Assert.False(File.Exists(Path.ChangeExtension(h264, ".part.mp4")));
        Assert.Contains("loudnorm", jobs[0].Command);
        Assert.Contains("subtitles=", jobs[0].Command);

        var discord = await probe.ProbeAsync(jobs[1].OutputPath!, CancellationToken.None);
        Assert.True(discord.SizeBytes < 9.5 * 1024 * 1024);

        var mp3 = await probe.ProbeAsync(jobs[3].OutputPath!, CancellationToken.None);
        Assert.Null(mp3.PrimaryVideo);

        var archive = await probe.ProbeAsync(jobs[6].OutputPath!, CancellationToken.None);
        Assert.Equal("hevc", archive.PrimaryVideo!.Codec);
        Assert.Equal(10, archive.PrimaryVideo.BitDepth);
        Assert.Single(archive.Subtitles); // yanındaki .srt MKV'ye eklendi

        Assert.Single(Directory.GetFiles(Path.Combine(_dir, "Çıktı", "Alt Klasor"), "rapor_*.csv"));
    }

    [FactIfFFmpeg]
    public async Task Default_av1_preset_works_on_a_build_without_svt_av1()
    {
        // gyan.dev "essentials" derlemesi böyledir: SVT-AV1 yok, libaom var. Varsayılan ön ayar orada da çalışmalı.
        var detected = await EncoderCatalog.DetectAsync(_locator.FFmpeg!, CancellationToken.None);
        if (!detected.Has("libaom-av1")) Assert.Skip("Bu ffmpeg'de libaom-av1 yok");
        // BtbN derlemesindeki libaom (2026-12-28'de görüldü) 10 bit kodlarken AVX2 kodunda çöküyor. Uygulama o derlemede SVT-AV1
        // kullandığı için kullanıcıyı etkilemiyor; burada denenen bizim seçeneklerimiz. libaom bu değişkenle en çok AVX kullanır.
        Environment.SetEnvironmentVariable("AOM_SIMD_CAPS", "0x7f");
        var small = new EncoderCatalog(detected.Available.Where(e => e is not ("libsvtav1" or "av1_nvenc" or "av1_qsv" or "av1_amf")));
        var probe = new MediaProbe(_locator);
        var engine = new BatchEngine(_locator, probe, () => small);
        var job = new ConversionJob(_clip, BuiltInPresets.All.First(p => p.Id == "youtube-4k-av1")) { Status = JobStatus.Ready };
        job.Settings.TrimEnd = 1;

        await engine.RunAsync([job], new BatchOptions { Destination = DestinationMode.SingleFolder, OutputRoot = Path.Combine(_dir, "aom") });

        Assert.True(job.Status == JobStatus.Completed, job.Error + "\n" + job.LogText);
        Assert.Contains("-c:v libaom-av1", job.Command);
        var output = await probe.ProbeAsync(job.OutputPath!, CancellationToken.None);
        Assert.Equal("av1", output.PrimaryVideo!.Codec);
        Assert.Equal(10, output.PrimaryVideo.BitDepth);
    }

    [FactIfFFmpeg]
    public async Task One_files_settings_give_the_same_kind_of_output_for_a_mixed_batch()
    {
        // Birbirine benzemeyen kaynaklar: farklı kapsayıcı, codec, yön, kare hızı; biri sessiz, ikisi aynı adlı.
        var src = Directory.CreateDirectory(Path.Combine(_dir, "Karışık")).FullName;
        var sub = Directory.CreateDirectory(Path.Combine(src, "alt")).FullName;
        string dikey = Path.Combine(src, "dikey.webm"), sessiz = Path.Combine(src, "sessiz.mov"), ayni = Path.Combine(sub, "dikey.mp4");
        await Task.WhenAll(
            Gen(["-f", "lavfi", "-i", "testsrc2=s=360x640:r=25:d=3", "-f", "lavfi", "-i", "sine=d=3", "-c:v", "libvpx", "-deadline", "realtime", "-c:a", "libopus", dikey]),
            Gen(["-f", "lavfi", "-i", "testsrc2=s=1280x720:r=24:d=3", "-c:v", "mpeg4", sessiz]),
            Gen(["-f", "lavfi", "-i", "testsrc2=s=640x480:r=30:d=3", "-f", "lavfi", "-i", "sine=d=3:r=44100", "-c:v", "libx264", "-preset", "ultrafast", "-c:a", "aac", ayni]));

        var (engine, probe) = await CreateEngine();
        string[] ids = ["youtube-1080-h264", "web-vp9", "prores-422-hq", "audio-mp3"]; // başta hepsi başka ayarda
        var jobs = new[] { _clip, dikey, sessiz, ayni }.Select((path, i) =>
            new ConversionJob(path, BuiltInPresets.All.First(p => p.Id == ids[i])) { Status = JobStatus.Ready, QueuePosition = i }).ToList();
        var first = jobs[0];
        first.Settings.Container = Container.Mkv;
        first.Settings.Video.Codec = VideoCodec.Hevc;
        first.Settings.Video.Backend = EncoderBackend.Cpu;
        first.Settings.Video.Speed = SpeedPreset.Fast;
        first.Settings.Picture.MaxHeight = 240;
        first.Settings.Audio.Codec = AudioCodec.Ac3;
        first.Settings.Subtitles.Mode = SubtitleMode.Drop;
        first.Settings.TrimEnd = 1;
        first.IsCustomized = true;
        jobs[2].Settings.TrimEnd = 2;
        foreach (var j in jobs.Skip(1)) j.CopySettingsFrom(first);

        var output = Path.Combine(_dir, "Hepsi");
        var summary = await engine.RunAsync(jobs, new BatchOptions { Destination = DestinationMode.SingleFolder, OutputRoot = output, CpuParallel = 2 });

        foreach (var j in jobs) Assert.True(j.Status == JobStatus.Completed, $"{j.FileName}: {j.Error}\n{j.LogText}");
        Assert.Equal(4, summary.Completed);
        Assert.Equal(4, Directory.GetFiles(output, "*.mkv").Length); // aynı adlılar birbirini ezmedi
        double[] seconds = [1, 3, 2, 3]; // kesim dosyaya özel
        for (var i = 0; i < jobs.Count; i++)
        {
            Assert.Contains(first.Preset.Tag, Path.GetFileName(jobs[i].OutputPath!));
            var media = await probe.ProbeAsync(jobs[i].OutputPath!, CancellationToken.None);
            Assert.Equal("hevc", media.PrimaryVideo!.Codec);
            Assert.Equal(240, media.PrimaryVideo.Height);
            Assert.Equal(i == 2 ? [] : ["ac3"], media.Audio.Select(a => a.Codec));
            Assert.InRange(media.Duration.TotalSeconds, seconds[i] - 0.2, seconds[i] + 0.2);
        }
    }

    [FactIfFFmpeg]
    public async Task Auto_crop_removes_letterbox()
    {
        var (engine, probe) = await CreateEngine();
        var preset = BuiltInPresets.All.First(p => p.Id == "youtube-1080-h264");
        var job = new ConversionJob(_letterbox, preset) { Status = JobStatus.Ready };
        job.Settings.Picture.AutoCrop = true;
        job.Settings.Video.Backend = EncoderBackend.Cpu;

        await engine.RunAsync([job], new BatchOptions { Destination = DestinationMode.BesideSource });
        Assert.True(job.Status == JobStatus.Completed, job.Error + "\n" + job.LogText);
        var outInfo = await probe.ProbeAsync(job.OutputPath!, CancellationToken.None);
        Assert.Equal(270, outInfo.PrimaryVideo!.Height);
    }

    [FactIfFFmpeg]
    public async Task Cancel_stops_ffmpeg_and_leaves_no_partial_file()
    {
        var (engine, probe) = await CreateEngine();
        var longClip = Path.Combine(_dir, "uzun.mp4");
        await Gen(["-f", "lavfi", "-i", "testsrc2=s=1280x720:r=30:d=120", "-c:v", "libx264", "-preset", "ultrafast", longClip]);

        var preset = BuiltInPresets.All.First(p => p.Id == "archive-hevc-10");
        var job = new ConversionJob(longClip, preset) { Status = JobStatus.Ready };
        var run = engine.RunAsync([job], new BatchOptions());
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while ((job.Status != JobStatus.Running || job.Progress <= 0) && !job.IsFinished && DateTime.UtcNow < deadline) await Task.Delay(100);
        Assert.Equal(JobStatus.Running, job.Status);
        engine.CancelAll();
        await run;

        Assert.Equal(JobStatus.Canceled, job.Status);
        var outDir = Path.Combine(_dir, "Dönüştürülenler");
        Assert.Empty(Directory.Exists(outDir) ? Directory.GetFiles(outDir) : []);
    }
}
