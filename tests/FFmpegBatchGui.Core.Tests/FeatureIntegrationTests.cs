using FFmpegBatchGui.Core.Models;
using FFmpegBatchGui.Core.Presets;
using FFmpegBatchGui.Core.Probing;
using FFmpegBatchGui.Core.Processes;
using FFmpegBatchGui.Core.Queue;
using FFmpegBatchGui.Core.Transcoding;

namespace FFmpegBatchGui.Core.Tests;

/// <summary>
/// Parça seçimi, kırpma, hız, filigran, GIF ve ek codec'ler gerçek ffmpeg ile uçtan uca: iki dilli bir kaynak
/// üretilir, kuyruk çalıştırılır ve çıktı dosyaları ffprobe ile ölçülür. PATH'te ffmpeg yoksa atlanır.
/// </summary>
public sealed class FeatureIntegrationTests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ffbatch-ft-" + Guid.NewGuid().ToString("N"));
    private readonly FFmpegLocator _locator = new();
    private string _clip = "";
    private string _logo = "";

    public async ValueTask InitializeAsync()
    {
        if (!_locator.IsAvailable) return;
        Directory.CreateDirectory(_dir);
        var srtEn = Path.Combine(_dir, "en.srt");
        var srtTr = Path.Combine(_dir, "tr.srt");
        await File.WriteAllTextAsync(srtEn, "1\n00:00:00,500 --> 00:00:03,000\nHello world\n");
        await File.WriteAllTextAsync(srtTr, "1\n00:00:00,500 --> 00:00:03,000\nMerhaba dünya\n");

        // 640×360, 4 sn; 1. ses Türkçe (440 Hz), 2. ses İngilizce (880 Hz); altyazılar İngilizce ve Türkçe.
        _clip = Path.Combine(_dir, "İki Dilli Klip.mkv");
        await Gen(["-f", "lavfi", "-i", "testsrc2=s=640x360:r=30:d=4",
                   "-f", "lavfi", "-i", "sine=f=440:d=4:sample_rate=48000",
                   "-f", "lavfi", "-i", "sine=f=880:d=4:sample_rate=48000",
                   "-i", srtEn, "-i", srtTr,
                   "-map", "0:v", "-map", "1:a", "-map", "2:a", "-map", "3:s", "-map", "4:s",
                   "-c:v", "libx264", "-preset", "ultrafast", "-c:a", "aac", "-ac", "2", "-c:s", "srt",
                   "-metadata:s:a:0", "language=tur", "-metadata:s:a:1", "language=eng",
                   "-metadata:s:s:0", "language=eng", "-metadata:s:s:1", "language=tur",
                   "-disposition:a:0", "default", "-disposition:a:1", "0", _clip]);

        // Boşluklu ve Türkçe karakterli yol: filtre içindeki kaçışların gerçekten çalıştığını gösterir.
        _logo = Path.Combine(_dir, "kanal logosu ğ.png");
        await Gen(["-f", "lavfi", "-i", "color=red@0.7:s=200x80,format=rgba", "-frames:v", "1", _logo]);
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

    private ConversionJob Job(string tag, Action<EncodeSettings> configure, string presetId = "youtube-1080-h264")
    {
        var preset = BuiltInPresets.All.First(p => p.Id == presetId).Clone(tag);
        preset.Tag = tag;
        preset.Settings.Video.Backend = EncoderBackend.Cpu;
        preset.Settings.Video.Speed = SpeedPreset.Fast;
        configure(preset.Settings);
        return new ConversionJob(_clip, preset) { Status = JobStatus.Ready };
    }

    private BatchOptions Options => new() { Destination = DestinationMode.SingleFolder, OutputRoot = Path.Combine(_dir, "Çıktı"), CpuParallel = 3 };

    private static void AssertCompleted(ConversionJob j) =>
        Assert.True(j.Status == JobStatus.Completed, $"{j.Preset.Name}: {j.Status} {j.Error}\n{j.LogText}");

    [FactIfFFmpeg]
    public async Task Tracks_are_picked_by_language_and_the_first_language_becomes_default()
    {
        var (engine, probe) = await CreateEngine();
        var english = Job("ingilizce", s =>
        {
            s.Container = Container.Mkv;
            s.Audio.Tracks = AudioTrackSelection.ByLanguage; s.Audio.Languages = "en";
            s.Subtitles.Languages = "tr";
            s.Audio.Normalize = true; // ölçüm de seçilen parçadan yapılmalı
        });
        var both = Job("ikisi", s =>
        {
            s.Audio.Tracks = AudioTrackSelection.ByLanguage; s.Audio.Languages = "İngilizce, Türkçe";
            s.Subtitles.Mode = SubtitleMode.BurnIn; s.Subtitles.Languages = "tr"; s.Subtitles.IncludeSidecar = false;
        });
        var missing = Job("yok", s => { s.Audio.Tracks = AudioTrackSelection.ByLanguage; s.Audio.Languages = "de"; });

        await engine.RunAsync([english, both, missing], Options);

        AssertCompleted(english);
        var e = await probe.ProbeAsync(english.OutputPath!, CancellationToken.None);
        Assert.Equal("eng", Assert.Single(e.Audio).Language);
        Assert.Equal("tur", Assert.Single(e.Subtitles).Language);
        Assert.Contains("-map 0:2", english.Command);
        Assert.Contains("measured_I", english.Command);

        AssertCompleted(both);
        var b = await probe.ProbeAsync(both.OutputPath!, CancellationToken.None);
        Assert.Equal(["eng", "tur"], b.Audio.Select(a => a.Language));
        Assert.True(b.Audio[0].IsDefault);
        Assert.False(b.Audio[1].IsDefault);
        Assert.Empty(b.Subtitles);                        // yakıldı, ayrı akış yok
        Assert.Contains(":si=1", both.Command);           // Türkçe, dosyadaki ikinci altyazı

        AssertCompleted(missing);
        var m = await probe.ProbeAsync(missing.OutputPath!, CancellationToken.None);
        Assert.Equal("tur", Assert.Single(m.Audio).Language); // istenen dil yok: ilk parça
        Assert.Contains("“de” dilinde ses yok", missing.LogText);
    }

    [FactIfFFmpeg]
    public async Task Crop_speed_fade_and_watermark_produce_the_expected_picture_and_duration()
    {
        var (engine, probe) = await CreateEngine();
        var square = Job("kare", s =>
        {
            s.Picture.CropAspect = "1:1";
            s.Picture.FlipHorizontal = true;
            s.Picture.Watermark.Path = _logo;
            s.Picture.Watermark.Opacity = 60;
            s.Speed = 2;
            s.FadeIn = 0.4; s.FadeOut = 0.4;
            s.Audio.GainDb = -6;
            s.Audio.Tracks = AudioTrackSelection.FirstOnly;
        });
        var slow = Job("agir", s =>
        {
            s.TrimStart = 1; s.TrimEnd = 3;      // 2 sn kaynak, yarı hızda 4 sn çıktı
            s.Speed = 0.5;
            s.Picture.CropLeft = 40; s.Picture.CropRight = 40; s.Picture.CropTop = 20;
            s.Picture.MaxHeight = 240;
            s.Picture.Watermark.Path = _logo; s.Picture.Watermark.Position = WatermarkPosition.Center;
            s.Video.TenBit = true; s.Video.Codec = VideoCodec.Hevc;   // filigran 10-bit'i bozmamalı
            s.Audio.Tracks = AudioTrackSelection.FirstOnly;
        });

        await engine.RunAsync([square, slow], Options);

        AssertCompleted(square);
        var q = await probe.ProbeAsync(square.OutputPath!, CancellationToken.None);
        Assert.Equal((360, 360), (q.PrimaryVideo!.Width, q.PrimaryVideo.Height));
        Assert.InRange(q.Duration.TotalSeconds, 1.8, 2.3);
        Assert.Equal(30, q.PrimaryVideo.FrameRate, 1);
        Assert.Empty(q.Subtitles);

        AssertCompleted(slow);
        var w = await probe.ProbeAsync(slow.OutputPath!, CancellationToken.None);
        Assert.Equal(240, w.PrimaryVideo!.Height);
        Assert.Equal(10, w.PrimaryVideo.BitDepth);
        Assert.InRange(w.Duration.TotalSeconds, 3.7, 4.4);
        Assert.Contains("crop=560:340:40:20", slow.Command);
        Assert.Contains("atempo=0.5", slow.Command);
    }

    [FactIfFFmpeg]
    public async Task Gif_and_extra_codecs_encode_and_verify()
    {
        var (engine, probe) = await CreateEngine();
        var gif = Job("gif", s => { s.TrimEnd = 2; s.Picture.MaxHeight = 180; s.Picture.Watermark.Path = _logo; }, "gif-480");
        var dnx = Job("dnx", s => s.Audio.Tracks = AudioTrackSelection.FirstOnly, "dnxhr-hq");
        var ac3 = Job("ac3", s => { s.Audio.Codec = AudioCodec.Ac3; s.Audio.BitrateKbps = 192; });
        var alac = Job("alac", s => { s.Container = Container.M4a; s.Audio.Codec = AudioCodec.Alac; s.Audio.Tracks = AudioTrackSelection.FirstOnly; });
        var vorbis = Job("vorbis", s => { s.Container = Container.WebM; s.Video.Codec = VideoCodec.Vp9; s.Video.Quality = 40; s.Audio.Codec = AudioCodec.Vorbis; }, "web-vp9");

        await engine.RunAsync([gif, dnx, ac3, alac, vorbis], Options);

        AssertCompleted(gif);
        Assert.EndsWith(".gif", gif.OutputPath);
        var g = await probe.ProbeAsync(gif.OutputPath!, CancellationToken.None);
        Assert.Equal("gif", g.PrimaryVideo!.Codec);
        Assert.Equal(180, g.PrimaryVideo.Height);
        Assert.Empty(g.Audio);
        Assert.InRange(g.Duration.TotalSeconds, 1.8, 2.2);
        Assert.Contains("palettegen", gif.Command);

        AssertCompleted(dnx);
        var d = await probe.ProbeAsync(dnx.OutputPath!, CancellationToken.None);
        Assert.Equal("dnxhd", d.PrimaryVideo!.Codec);
        Assert.EndsWith(".mov", dnx.OutputPath);

        AssertCompleted(ac3);
        var a = await probe.ProbeAsync(ac3.OutputPath!, CancellationToken.None);
        Assert.All(a.Audio, x => Assert.Equal("ac3", x.Codec));
        Assert.Equal(2, a.Audio.Count);

        AssertCompleted(alac);
        var l = await probe.ProbeAsync(alac.OutputPath!, CancellationToken.None);
        Assert.Equal("alac", Assert.Single(l.Audio).Codec);
        Assert.Null(l.PrimaryVideo);

        AssertCompleted(vorbis);
        var v = await probe.ProbeAsync(vorbis.OutputPath!, CancellationToken.None);
        Assert.All(v.Audio, x => Assert.Equal("vorbis", x.Codec));
    }

    [FactIfFFmpeg]
    public async Task Missing_watermark_file_fails_the_job_with_a_plain_message_instead_of_a_filter_error()
    {
        var (engine, _) = await CreateEngine();
        var job = Job("logosuz", s => s.Picture.Watermark.Path = Path.Combine(_dir, "silinmiş logo.png"));

        await engine.RunAsync([job], Options);

        Assert.Equal(JobStatus.Failed, job.Status);
        Assert.StartsWith("Filigran resmi bulunamadı", job.Error);
        Assert.Equal(FixAction.OpenSettings, job.FixAction);
        Assert.False(Directory.Exists(Path.Combine(_dir, "Çıktı")) && Directory.EnumerateFiles(Path.Combine(_dir, "Çıktı"), "*logosuz*").Any());
    }
}
