using FFmpegBatchGui.Core.Models;
using FFmpegBatchGui.Core.Output;
using FFmpegBatchGui.Core.Presets;
using FFmpegBatchGui.Core.Probing;
using FFmpegBatchGui.Core.Processes;
using FFmpegBatchGui.Core.Queue;
using FFmpegBatchGui.Core.Transcoding;

namespace FFmpegBatchGui.Core.Tests;

/// <summary>Arşiv küçültmenin kararları: hangi kaynak atlanır, hangi çıktı tutulur, çıktı nereye yazılır.</summary>
public class ArchivePolicyTests
{
    private static EncodeSettings To(VideoCodec codec, Action<EncodeSettings>? configure = null)
    {
        var s = new EncodeSettings { Container = Container.Mkv };
        s.Video.Codec = codec;
        configure?.Invoke(s);
        return s;
    }

    private static readonly BatchOptions Skipping = new() { SkipEfficientSources = true };

    [Fact]
    public void Source_in_the_target_codec_or_a_better_one_is_skipped()
    {
        var hevc = TestData.Hdr();   // HEVC kaynak
        var h264 = TestData.Sdr();   // H.264 kaynak

        Assert.NotNull(ArchivePolicy.SkipReason(To(VideoCodec.Hevc), hevc, Skipping));   // HEVC → HEVC
        Assert.NotNull(ArchivePolicy.SkipReason(To(VideoCodec.H264), hevc, Skipping));   // HEVC → H.264: geriye gitmek
        Assert.NotNull(ArchivePolicy.SkipReason(To(VideoCodec.Vp9), hevc, Skipping));    // aynı kuşak
        Assert.Null(ArchivePolicy.SkipReason(To(VideoCodec.Av1), hevc, Skipping));       // HEVC → AV1: kazanç var
        Assert.Null(ArchivePolicy.SkipReason(To(VideoCodec.Hevc), h264, Skipping));      // H.264 → HEVC
        Assert.NotNull(ArchivePolicy.SkipReason(To(VideoCodec.H264), h264, Skipping));   // H.264 → H.264

        Assert.Contains("HEVC", ArchivePolicy.SkipReason(To(VideoCodec.Hevc), hevc, Skipping));
    }

    [Fact]
    public void Nothing_is_skipped_unless_the_option_is_on()
    {
        Assert.Null(ArchivePolicy.SkipReason(To(VideoCodec.Hevc), TestData.Hdr(), new BatchOptions()));
    }

    [Fact]
    public void A_job_that_changes_the_picture_is_never_skipped()
    {
        var hevc = TestData.Hdr();   // 2160p
        // Küçültme, kesme, hız, yakılan altyazı: amaç sıkıştırma değil, dosyanın kendisi değişiyor.
        Assert.Null(ArchivePolicy.SkipReason(To(VideoCodec.Hevc, s => s.Picture.MaxHeight = 1080), hevc, Skipping));
        Assert.Null(ArchivePolicy.SkipReason(To(VideoCodec.Hevc, s => s.TrimEnd = 30), hevc, Skipping));
        Assert.Null(ArchivePolicy.SkipReason(To(VideoCodec.Hevc, s => s.Speed = 2), hevc, Skipping));
        Assert.Null(ArchivePolicy.SkipReason(To(VideoCodec.Hevc, s => s.Subtitles.Mode = SubtitleMode.BurnIn), hevc, Skipping));
        Assert.Null(ArchivePolicy.SkipReason(To(VideoCodec.Hevc, s => s.Color.ToneMapToSdr = true), hevc, Skipping));
        // Kaynaktan büyük bir sınır hiçbir şeyi değiştirmez: yine atlanır.
        Assert.NotNull(ArchivePolicy.SkipReason(To(VideoCodec.Hevc, s => s.Picture.MaxHeight = 2160), hevc, Skipping));
    }

    [Fact]
    public void Lossless_and_editing_codecs_are_outside_the_rule()
    {
        // ProRes, FFV1, kopyalama: kullanıcı küçültmeyi değil o biçimi istiyor.
        foreach (var codec in new[] { VideoCodec.ProRes, VideoCodec.Ffv1, VideoCodec.DnxHr, VideoCodec.Copy, VideoCodec.None })
            Assert.Null(ArchivePolicy.SkipReason(To(codec), TestData.Hdr(), Skipping));
        Assert.Equal(0, ArchivePolicy.Generation("mpeg2video"));
        Assert.Equal(0, ArchivePolicy.Generation((string?)null));
        Assert.True(ArchivePolicy.Generation("av1") > ArchivePolicy.Generation("hevc"));
        Assert.True(ArchivePolicy.Generation("hevc") > ArchivePolicy.Generation("h264"));
    }

    [Theory]
    [InlineData(1000, 900, 10, true)]    // tam %10
    [InlineData(1000, 901, 10, false)]
    [InlineData(1000, 400, 50, true)]
    [InlineData(1000, 1200, 0, false)]   // büyüyen çıktı hiçbir eşikte tutulmaz
    [InlineData(1000, 1000, 0, true)]
    public void Output_is_kept_only_when_it_saves_the_asked_share(long source, long output, int percent, bool keep)
    {
        Assert.Equal(keep, ArchivePolicy.IsWorthKeeping(source, output, percent));
    }

    [Fact]
    public void Prediction_stops_the_encode_only_when_it_misses_by_a_clear_margin()
    {
        // %10 isteniyor: 900'e kadar tutulur. Tahmin 1000 ise sınırda sayılır ve kodlanır; 1100 ise kodlanmaz.
        Assert.False(ArchivePolicy.IsHopeless(1000, 850, 10));
        Assert.False(ArchivePolicy.IsHopeless(1000, 1000, 10));
        Assert.True(ArchivePolicy.IsHopeless(1000, 1100, 10));
    }

    [Fact]
    public void Size_check_applies_only_when_output_and_source_hold_the_same_content()
    {
        var media = TestData.Sdr();
        Assert.True(ArchivePolicy.IsComparable(To(VideoCodec.Hevc), media));
        Assert.False(ArchivePolicy.IsComparable(To(VideoCodec.Hevc, s => s.TrimStart = 10), media));
        Assert.False(ArchivePolicy.IsComparable(To(VideoCodec.Hevc, s => s.Speed = 2), media));
        Assert.False(ArchivePolicy.IsComparable(To(VideoCodec.None), media));   // yalnızca ses çıkarılıyor
    }

    // ---------------------------------------------------------------- orijinalin yerine

    private static readonly string Dir = Path.Combine(Path.GetTempPath(), "arsiv");
    private static OutputRequest Request(string file, Container container, params string[] otherParts)
    {
        var s = new EncodeSettings { Container = container };
        return new OutputRequest { SourcePath = Path.Combine(Dir, file), Preset = BuiltInPresets.All[0], Settings = s, OtherParts = otherParts };
    }

    [Fact]
    public void Replace_mode_gives_the_output_the_name_of_the_source()
    {
        var o = new BatchOptions { Destination = DestinationMode.ReplaceSource, NameTemplate = "{ad}_{önayar}", PresetSubfolder = true, TransliterateTurkish = true };
        var source = Path.Combine(Dir, "Düğün 2019.mp4");
        bool Exists(string p) => p == source;

        // Uzantı değişiyor: aynı klasör, aynı ad; şablon, alt klasör ve karakter çevirisi uygulanmaz.
        Assert.Equal(Path.Combine(Dir, "Düğün 2019.mkv"), OutputPathResolver.Resolve(Request("Düğün 2019.mp4", Container.Mkv), o, Exists));
        // Uzantı da aynı: çıktı kaynağın ta kendisidir (kuyruk önce orijinali kenara çeker).
        Assert.Equal(source, OutputPathResolver.Resolve(Request("Düğün 2019.mp4", Container.Mp4), o, Exists));
        Assert.Equal(Dir, OutputPathResolver.ResolveDirectory(Request("Düğün 2019.mp4", Container.Mkv), o));
    }

    [Fact]
    public void Replace_mode_never_takes_the_name_of_another_file()
    {
        var o = new BatchOptions { Destination = DestinationMode.ReplaceSource };
        // Yanında aynı adlı bir .mkv zaten var: o başka bir dosyadır, üzerine yazılmaz.
        bool Exists(string p) => p == Path.Combine(Dir, "film.mp4") || p == Path.Combine(Dir, "film.mkv");
        Assert.Equal(Path.Combine(Dir, "film_2.mkv"), OutputPathResolver.Resolve(Request("film.mp4", Container.Mkv), o, Exists));

        o.Conflict = ConflictPolicy.Skip;
        Assert.Null(OutputPathResolver.Resolve(Request("film.mp4", Container.Mkv), o, Exists));
    }

    [Fact]
    public void Merged_job_in_replace_mode_gets_its_own_name()
    {
        var o = new BatchOptions { Destination = DestinationMode.ReplaceSource };
        var other = Path.Combine(Dir, "b.mp4");
        var output = OutputPathResolver.Resolve(Request("a.mp4", Container.Mp4, other), o, _ => false);
        Assert.Equal(Path.Combine(Dir, "a" + OutputPathResolver.MergedSuffix + ".mp4"), output);
    }
}

/// <summary>Arşiv küçültme, gerçek FFmpeg ile uçtan uca. PATH'te ffmpeg yoksa atlanır.</summary>
public sealed class ArchiveIntegrationTests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ffbatch-arsiv-" + Guid.NewGuid().ToString("N"));
    private readonly FFmpegLocator _locator = new();
    private EncoderCatalog _catalog = EncoderCatalog.SoftwareOnly;

    public async ValueTask InitializeAsync()
    {
        if (!_locator.IsAvailable) return;
        Directory.CreateDirectory(_dir);
        _catalog = await EncoderCatalog.DetectAsync(_locator.FFmpeg!, CancellationToken.None);
    }

    public ValueTask DisposeAsync()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch (IOException) { }
        return ValueTask.CompletedTask;
    }

    /// <summary>Gürültülü, yüksek bit hızlı kaynak: yeniden kodlanınca belirgin biçimde küçülür.</summary>
    private Task<string> Fat(string name) => Gen(name, "-c:v", "libx264", "-preset", "ultrafast", "-crf", "8");
    /// <summary>Zaten çok sıkıştırılmış kaynak: aynı codec'le yüksek kalitede kodlanınca büyür.</summary>
    private Task<string> Lean(string name) => Gen(name, "-c:v", "libx264", "-preset", "slow", "-crf", "42");

    private async Task<string> Gen(string name, params string[] codec)
    {
        var path = Path.Combine(_dir, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string[] args = ["-hide_banner", "-y", "-f", "lavfi", "-i", "testsrc2=s=320x180:r=30:d=3,noise=alls=12:allf=t",
            "-f", "lavfi", "-i", "sine=frequency=440:duration=3", .. codec, "-pix_fmt", "yuv420p", "-c:a", "aac", "-b:a", "64k", "-shortest", path];
        var (code, _, err) = await ProcessRunner.CaptureAsync(_locator.FFmpeg!, args, CancellationToken.None);
        Assert.True(code == 0, err);
        return path;
    }

    private BatchEngine Engine(Func<EncoderCatalog, QualityMetric?>? metric = null) =>
        new(_locator, new MediaProbe(_locator), () => _catalog) { QualityMetricFor = metric ?? QualityMetric.BestFor };

    private static ConversionJob Job(string source, VideoCodec codec, int quality, Container container = Container.Mp4, Action<EncodeSettings>? configure = null)
    {
        var preset = BuiltInPresets.All.First(p => p.Id == "youtube-1080-h264").Clone("arşiv");
        preset.Tag = "arsiv";
        var s = preset.Settings;
        s.Container = container;
        s.Video.Codec = codec; s.Video.Backend = EncoderBackend.Cpu; s.Video.Speed = SpeedPreset.Fast;
        s.Video.RateControl = RateControl.ConstantQuality; s.Video.Quality = quality;
        s.Picture.MaxHeight = null;
        s.Audio.Codec = AudioCodec.Copy;
        configure?.Invoke(s);
        return new ConversionJob(source, preset) { Status = JobStatus.Ready };
    }

    private BatchOptions Options(Action<BatchOptions>? configure = null)
    {
        var o = new BatchOptions { Destination = DestinationMode.SingleFolder, OutputRoot = Path.Combine(_dir, "çıktı"), NameTemplate = "{ad}_{önayar}" };
        configure?.Invoke(o);
        return o;
    }

    private static string[] Leftovers(string dir) => Directory.Exists(dir) ? Directory.GetFiles(dir, "*.part.*", SearchOption.AllDirectories) : [];

    [FactIfFFmpeg]
    public async Task Output_that_does_not_shrink_is_deleted_and_the_source_is_untouched()
    {
        var source = await Lean("zaten-kucuk.mp4");
        var before = new FileInfo(source).Length;
        var job = Job(source, VideoCodec.H264, 12);   // çok daha yüksek kalite: çıktı büyür

        var summary = await Engine().RunAsync([job], Options(o => { o.KeepOnlyIfSmaller = true; o.Source = SourceAction.MoveToArchive; }));

        Assert.True(job.Status == JobStatus.Skipped, $"{job.Status} {job.Error}\n{job.LogText}");
        Assert.Contains("orijinal yerinde", job.Error);
        Assert.Equal(1, summary.Skipped);
        // Çıktı da geçici dosya da kalmaz; kaynak taşınmaz (kaynak işlemi yalnızca başarılı işte uygulanır).
        Assert.False(File.Exists(job.OutputPath), "Tutulmayan çıktı diskte kaldı.");
        Assert.Empty(Leftovers(_dir));
        Assert.Equal(before, new FileInfo(source).Length);
        Assert.False(Directory.Exists(Path.Combine(_dir, "Arşiv")));
    }

    [FactIfFFmpeg]
    public async Task Output_that_shrinks_enough_is_kept_and_a_small_gain_is_not()
    {
        var source = await Fat("buyuk.mp4");
        var size = new FileInfo(source).Length;

        var kept = Job(source, VideoCodec.H264, 20);
        await Engine().RunAsync([kept], Options(o => { o.KeepOnlyIfSmaller = true; o.MinSavingPercent = 30; }));
        Assert.True(kept.Status == JobStatus.Completed, $"{kept.Status} {kept.Error}\n{kept.LogText}");
        Assert.True(kept.OutputSize <= size * 0.7, $"{size} → {kept.OutputSize}");

        // Aynı kodlama, erişilemeyecek bir eşikle: küçülse de yeterli sayılmaz.
        var rejected = Job(source, VideoCodec.H264, 20);
        rejected.Preset.Tag = "yetersiz";
        var actual = ArchivePolicy.SavingPercent(size, kept.OutputSize);
        await Engine().RunAsync([rejected], Options(o => { o.KeepOnlyIfSmaller = true; o.MinSavingPercent = 95; }));
        Assert.True(actual < 95, $"Test verisi beklenenden iyi sıkıştı: %{actual:0}");
        Assert.True(rejected.Status == JobStatus.Skipped, $"{rejected.Status} {rejected.Error}");
        Assert.Contains("%95", rejected.Error);
        Assert.False(File.Exists(rejected.OutputPath));

        // Denetim kapalıyken büyüyen çıktı da tutulur (yükleme ön ayarlarında beklenen budur).
        var lean = await Lean("kucuk.mp4");
        var bigger = Job(lean, VideoCodec.H264, 12);
        await Engine().RunAsync([bigger], Options());
        Assert.True(bigger.Status == JobStatus.Completed, bigger.Error);
        Assert.True(bigger.OutputSize > new FileInfo(lean).Length);
    }

    [FactIfFFmpeg]
    public async Task Trimmed_job_is_not_judged_by_its_size()
    {
        // Kesilen işte çıktı kaynaktan zaten kısadır; boyut karşılaştırması anlamsız olur ve uygulanmaz.
        var source = await Lean("kesilecek.mp4");
        var job = Job(source, VideoCodec.H264, 12, configure: s => s.TrimEnd = 1);
        await Engine().RunAsync([job], Options(o => { o.KeepOnlyIfSmaller = true; o.MinSavingPercent = 95; }));
        Assert.True(job.Status == JobStatus.Completed, $"{job.Status} {job.Error}\n{job.LogText}");
    }

    [FactIfFFmpeg]
    public async Task Source_already_in_the_target_codec_is_skipped_without_running_ffmpeg()
    {
        var hevc = await Gen("zaten-hevc.mkv", "-c:v", "libx265", "-preset", "ultrafast", "-crf", "30");
        var same = Job(hevc, VideoCodec.Hevc, 28, Container.Mkv);
        var smaller = Job(hevc, VideoCodec.Hevc, 28, Container.Mkv, s => s.Picture.MaxHeight = 90);   // küçültme: atlanmaz
        smaller.Preset.Tag = "kucuk";
        var off = Job(hevc, VideoCodec.Hevc, 28, Container.Mkv);
        off.Preset.Tag = "kapali";

        await Engine().RunAsync([same, smaller], Options(o => o.SkipEfficientSources = true));
        Assert.True(same.Status == JobStatus.Skipped, $"{same.Status} {same.Error}");
        Assert.Contains("HEVC", same.Error);
        Assert.Equal("", same.Command);          // ffmpeg hiç çalışmadı
        Assert.Null(same.OutputPath);
        Assert.True(smaller.Status == JobStatus.Completed, $"{smaller.Status} {smaller.Error}\n{smaller.LogText}");

        await Engine().RunAsync([off], Options());
        Assert.True(off.Status == JobStatus.Completed, off.Error);
    }

    [FactIfFFmpeg]
    public async Task Replacing_with_the_same_extension_keeps_the_original_under_a_new_name()
    {
        var source = await Fat(Path.Combine("yerinde", "Tatil 2019.mp4"));
        var originalSize = new FileInfo(source).Length;
        var stamp = new DateTime(2019, 7, 14, 10, 30, 0);
        File.SetLastWriteTime(source, stamp);

        var job = Job(source, VideoCodec.H264, 34);
        await Engine().RunAsync([job], new BatchOptions { Destination = DestinationMode.ReplaceSource, KeepOnlyIfSmaller = true, Verify = false });

        Assert.True(job.Status == JobStatus.Completed, $"{job.Status} {job.Error}\n{job.LogText}");
        Assert.Equal(source, job.OutputPath);
        // Kaynağın adında artık küçülmüş dosya var; orijinal aynı klasörde ".orijinal" adıyla duruyor.
        var kept = Path.Combine(Path.GetDirectoryName(source)!, "Tatil 2019.orijinal.mp4");
        Assert.True(File.Exists(kept), "Orijinal saklanmadı.");
        Assert.Equal(originalSize, new FileInfo(kept).Length);
        Assert.True(new FileInfo(source).Length < originalSize);
        Assert.Equal(job.OutputSize, new FileInfo(source).Length);
        Assert.Equal(stamp, File.GetLastWriteTime(source));   // tarih çıktıya taşındı
        // Doğrulama kapalı istenmiş olsa da yerine yazarken yapılır.
        Assert.Contains("Doğrulandı", job.LogText);
        Assert.Empty(Leftovers(_dir));
        Assert.Equal(2, Directory.GetFiles(Path.GetDirectoryName(source)!).Length);
    }

    [FactIfFFmpeg]
    public async Task Replacing_moves_the_original_to_the_archive_folder()
    {
        var source = await Fat(Path.Combine("tasinan", "film.mp4"));
        var originalSize = new FileInfo(source).Length;
        var archive = Path.Combine(_dir, "eski");
        // Arşivde aynı adlı bir dosya zaten var: üzerine yazılmaz, numara alır.
        Directory.CreateDirectory(archive);
        await File.WriteAllTextAsync(Path.Combine(archive, "film.mp4"), "başka dosya");

        var job = Job(source, VideoCodec.Hevc, 30, Container.Mkv);
        await Engine().RunAsync([job], new BatchOptions { Destination = DestinationMode.ReplaceSource, Source = SourceAction.MoveToArchive, ArchiveFolder = archive });

        Assert.True(job.Status == JobStatus.Completed, $"{job.Status} {job.Error}\n{job.LogText}");
        var output = Path.Combine(Path.GetDirectoryName(source)!, "film.mkv");
        Assert.Equal(output, job.OutputPath);
        Assert.True(File.Exists(output));
        Assert.False(File.Exists(source), "Orijinal yerinde kaldı.");
        Assert.Equal(originalSize, new FileInfo(Path.Combine(archive, "film_2.mp4")).Length);
        Assert.Equal("başka dosya", await File.ReadAllTextAsync(Path.Combine(archive, "film.mp4")));
    }

    [FactIfFFmpeg]
    public async Task Replacing_leaves_everything_in_place_when_the_output_is_rejected_or_broken()
    {
        // Küçülmeyen çıktı: orijinal ne taşınır ne yeniden adlandırılır.
        var lean = await Lean(Path.Combine("dokunulmaz", "kucuk.mp4"));
        var size = new FileInfo(lean).Length;
        var job = Job(lean, VideoCodec.H264, 12);
        await Engine().RunAsync([job], new BatchOptions { Destination = DestinationMode.ReplaceSource, KeepOnlyIfSmaller = true });
        Assert.True(job.Status == JobStatus.Skipped, $"{job.Status} {job.Error}");
        Assert.Equal(size, new FileInfo(lean).Length);
        Assert.Equal([lean], Directory.GetFiles(Path.GetDirectoryName(lean)!));

        // Kodlama başarısız: orijinal yerinde.
        var fat = await Fat(Path.Combine("dokunulmaz2", "buyuk.mp4"));
        var broken = Job(fat, VideoCodec.H264, 30, configure: s => s.Custom.OutputArgs = "-boyle_bir_secenek_yok 1");
        await Engine().RunAsync([broken], new BatchOptions { Destination = DestinationMode.ReplaceSource });
        Assert.Equal(JobStatus.Failed, broken.Status);
        Assert.Equal([fat], Directory.GetFiles(Path.GetDirectoryName(fat)!));
    }

    [FactIfFFmpeg]
    public async Task Measurement_that_predicts_no_saving_stops_before_the_long_encode()
    {
        // Hedef kalite araması örnekleri kodlar; bulduğu kaliteyle dosyanın büyüyeceği belliyse asıl kodlama yapılmaz.
        var lean = await Lean("olcum.mp4");
        var job = Job(lean, VideoCodec.H264, 23, configure: s => { s.Video.RateControl = RateControl.TargetQuality; s.Video.TargetVmaf = 99.9; });

        await Engine(_ => QualityMetric.Ssim).RunAsync([job], Options(o => o.KeepOnlyIfSmaller = true));

        Assert.True(job.Status == JobStatus.Skipped, $"{job.Status} {job.Error}\n{job.LogText}");
        Assert.Contains("Ölçüme göre", job.Error);
        Assert.Equal("", job.Command);   // asıl kodlama hiç başlamadı
        Assert.False(File.Exists(job.OutputPath));
        Assert.Empty(Leftovers(_dir));
    }
}
