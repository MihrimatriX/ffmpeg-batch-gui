using System.Runtime.CompilerServices;
using System.Globalization;
using System.Text.RegularExpressions;
using FFmpegBatchGui.Core.Models;
using FFmpegBatchGui.Core.Presets;
using FFmpegBatchGui.Core.Probing;
using FFmpegBatchGui.Core.Processes;
using FFmpegBatchGui.Core.Queue;
using FFmpegBatchGui.Core.Transcoding;

namespace FFmpegBatchGui.Core.Tests;

/// <summary>PATH'teki ffmpeg libvmaf ile derlenmemişse atlanır (Linux dağıtımlarının paketlerinde çoğunlukla yoktur).</summary>
public sealed class FactIfVmafAttribute : FactAttribute
{
    private static readonly Lazy<bool> Available = new(() =>
    {
        var ffmpeg = new FFmpegLocator().FFmpeg;
        if (ffmpeg is null || new FFmpegLocator().FFprobe is null) return false;
        var (_, stdout, _) = ProcessRunner.CaptureAsync(ffmpeg, ["-hide_banner", "-filters"], CancellationToken.None).GetAwaiter().GetResult();
        return EncoderCatalog.ParseFilterList(stdout).Contains("libvmaf");
    });

    public FactIfVmafAttribute([CallerFilePath] string? file = null, [CallerLineNumber] int line = -1) : base(file, line)
    {
        if (!Available.Value) Skip = "ffmpeg bulunamadı ya da libvmaf ile derlenmemiş";
    }
}

/// <summary>
/// "Hedef kalite" gerçek ffmpeg ile uçtan uca: örnekler kodlanır, kaynakla karşılaştırılır, bulunan değerle asıl
/// kodlama yapılır. libvmaf her ffmpeg derlemesinde bulunmadığı için akış SSIM ile sınanır (aynı iki girişli filtre
/// zinciri, yalnızca son filtre farklı); gerçek VMAF ölçümü libvmaf varsa ayrıca çalışır. PATH'te ffmpeg yoksa atlanır.
/// </summary>
public sealed partial class QualityIntegrationTests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ffbatch-kl-" + Guid.NewGuid().ToString("N"));
    private readonly FFmpegLocator _locator = new();
    private string _clip = "", _long = "", _partA = "", _partB = "", _logo = "";

    public async ValueTask InitializeAsync()
    {
        if (!_locator.IsAvailable) return;
        Directory.CreateDirectory(_dir);
        var srt = Path.Combine(_dir, "tr.srt");
        await File.WriteAllTextAsync(srt, "1\n00:00:00,500 --> 00:00:05,500\nMerhaba dünya\n");

        // Hafif kumlu görüntü: kalite düştükçe puanın düzenli düşmesi için. 6 sn olduğundan tamamı örnek sayılır.
        _clip = Path.Combine(_dir, "Kumlu Klip ğ.mkv");
        await Gen(["-f", "lavfi", "-i", "testsrc2=s=640x360:r=30:d=6,noise=alls=4:allf=t", "-f", "lavfi", "-i", "sine=f=440:d=6:sample_rate=48000", "-i", srt,
                   "-c:v", "libx264", "-preset", "ultrafast", "-crf", "8", "-pix_fmt", "yuv420p", "-c:a", "aac", "-ac", "2", "-c:s", "srt",
                   "-metadata:s:s:0", "language=tur", _clip]);

        // 24 sn: iki ayrı örnek alınır ve her biri için videonun ortasına atlanır.
        _long = Path.Combine(_dir, "uzun.mp4");
        await Gen(["-f", "lavfi", "-i", "testsrc2=s=320x180:r=15:d=24,noise=alls=4:allf=t", "-c:v", "libx264", "-preset", "ultrafast", "-crf", "10", "-pix_fmt", "yuv420p", _long]);

        _partA = Path.Combine(_dir, "bölüm 1.mp4");
        _partB = Path.Combine(_dir, "bölüm 2.mp4");
        foreach (var part in new[] { _partA, _partB })
            await Gen(["-f", "lavfi", "-i", "testsrc2=s=320x180:r=30:d=3,noise=alls=4:allf=t", "-c:v", "libx264", "-preset", "ultrafast", "-crf", "10", "-pix_fmt", "yuv420p", part]);

        _logo = Path.Combine(_dir, "logo.png");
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

    private async Task<(int ExitCode, string Stderr)> Run(IReadOnlyList<string> args, CancellationToken ct)
    {
        var (code, _, err) = await ProcessRunner.CaptureAsync(_locator.FFmpeg!, ["-hide_banner", "-nostats", "-y", .. args], ct, TimeSpan.FromMinutes(3));
        return (code, err);
    }

    private static EncodeSettings Settings(Action<EncodeSettings>? configure = null)
    {
        var s = new EncodeSettings();
        s.Video.Backend = EncoderBackend.Cpu;
        s.Video.Speed = SpeedPreset.Fast;
        s.Video.RateControl = RateControl.TargetQuality;
        configure?.Invoke(s);
        return s;
    }

    private static BuildRequest Request(MediaInfo media, EncodeSettings settings, EncoderCatalog catalog, string? list = null)
    {
        var s = SettingsNormalizer.Normalize(settings, media).Settings;
        return new BuildRequest
        {
            Media = media,
            Settings = s,
            Encoder = catalog.Resolve(s.Video.Codec, s.Video.Backend),
            OutputPath = "kullanılmıyor" + EncodeSettings.ExtensionFor(s.Container),
            ConcatList = list
        };
    }

    private BatchEngine Engine(EncoderCatalog catalog, Func<EncoderCatalog, QualityMetric?> metric) =>
        new(_locator, new MediaProbe(_locator), () => catalog) { QualityMetricFor = metric };

    private ConversionJob Job(string tag, IReadOnlyList<string> sources, Action<EncodeSettings>? configure = null)
    {
        var preset = BuiltInPresets.All.First(p => p.Id == "youtube-1080-h264").Clone(tag);
        preset.Tag = tag;
        preset.Settings.Video.Backend = EncoderBackend.Cpu;
        preset.Settings.Video.Speed = SpeedPreset.Fast;
        preset.Settings.Video.RateControl = RateControl.TargetQuality;
        configure?.Invoke(preset.Settings);
        return new ConversionJob(sources, preset) { Status = JobStatus.Ready };
    }

    private BatchOptions Options => new() { Destination = DestinationMode.SingleFolder, OutputRoot = Path.Combine(_dir, "Çıktı"), NameTemplate = "{ad}_{önayar}", CpuParallel = 3 };

    private static void AssertCompleted(ConversionJob j) =>
        Assert.True(j.Status == JobStatus.Completed, $"{j.Preset.Name}: {j.Status} {j.Error}\n{j.LogText}");

    private static string[] LeftoverWorkDirs(ConversionJob j) =>
        Directory.Exists(AppPaths.Temp) ? Directory.GetFileSystemEntries(AppPaths.Temp, $"ffbatch_{j.Id:N}*") : [];

    [GeneratedRegex(@"Seçilen kalite: CRF (\d+) \(\S+ ([0-9.,]+); (\d+) deneme")]
    private static partial Regex ChosenRegex();

    private static (int Quality, double Score, int Probes) Chosen(ConversionJob j)
    {
        var m = ChosenRegex().Match(j.LogText);
        Assert.True(m.Success, j.LogText);
        return (int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture),
                double.Parse(m.Groups[2].Value.Replace(',', '.'), CultureInfo.InvariantCulture),
                int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture));
    }

    [FactIfFFmpeg]
    public async Task Samples_are_encoded_and_scored_through_every_kind_of_filter_chain()
    {
        var probe = new MediaProbe(_locator);
        var catalog = await EncoderCatalog.DetectAsync(_locator.FFmpeg!, CancellationToken.None);
        var clip = await probe.ProbeAsync(_clip, CancellationToken.None);
        var longClip = await probe.ProbeAsync(_long, CancellationToken.None);
        var merged = MergePlan.Combine([await probe.ProbeAsync(_partA, CancellationToken.None), await probe.ProbeAsync(_partB, CancellationToken.None)]);
        var list = Path.Combine(_dir, "liste.txt");
        await File.WriteAllTextAsync(list, MergePlan.ListFile(merged.Parts.Select(p => p.Path)), new System.Text.UTF8Encoding(false));
        var work = Directory.CreateDirectory(Path.Combine(_dir, "deneme")).FullName;

        var scenarios = new List<(string Name, BuildRequest Request)>
        {
            ("düz", Request(clip, Settings(), catalog)),
            ("kırp + küçült", Request(clip, Settings(s => { s.Picture.CropAspect = "1:1"; s.Picture.MaxHeight = 240; }), catalog)),
            ("filigran + hız + döndür", Request(clip, Settings(s => { s.Picture.Watermark.Path = _logo; s.Speed = 2; s.Picture.Rotate = 90; }), catalog)),
            ("yakılan altyazı + gürültü azaltma", Request(clip, Settings(s => { s.Subtitles.Mode = SubtitleMode.BurnIn; s.Subtitles.IncludeSidecar = false; s.Picture.Denoise = DenoiseLevel.Light; s.TrimStart = 1; s.TrimEnd = 5; }), catalog)),
            ("kare hızı sınırı + elle kırpma", Request(clip, Settings(s => { s.Picture.MaxFps = 15; s.Picture.CropLeft = 40; s.Picture.CropTop = 20; }), catalog)),
            ("iki örnek, ortaya atlayarak", Request(longClip, Settings(), catalog)),
            ("liste dosyasıyla birleştirme", Request(merged, Settings(), catalog, list)),
        };
        if (catalog.Has("libvpx-vp9"))
            scenarios.Add(("VP9 WebM", Request(clip, Settings(s => { s.Container = Container.WebM; s.Video.Codec = VideoCodec.Vp9; }), catalog)));
        if (catalog.Has("libx265"))
            scenarios.Add(("HEVC 10-bit MKV", Request(clip, Settings(s => { s.Container = Container.Mkv; s.Video.Codec = VideoCodec.Hevc; s.Video.TenBit = true; }), catalog)));

        foreach (var (name, request) in scenarios)
        {
            var samples = QualitySearch.PlanSamples(request.Settings, request.Media);
            var log = new List<string>();
            var result = await QualitySearch.ProbeAsync(request, samples, 30, QualityMetric.Ssim, work, Run, CancellationToken.None, log.Add);

            Assert.True(result is not null, $"{name}: {string.Join(" | ", log)}");
            Assert.True(result.Score is > 50 and <= 100, $"{name}: puan {result.Score}");
            Assert.True(result.Bytes > 0, name);
            Assert.Empty(Directory.GetFiles(work));     // örnek dosyaları ölçümden sonra silinir
        }
        Assert.Equal(2, QualitySearch.PlanSamples(scenarios[5].Request.Settings, longClip).Count);

        // Daha iyi kalite daha yüksek puan ve daha büyük dosya demektir; arama bu sıraya güvenir.
        var plain = scenarios[0].Request;
        var whole = QualitySearch.PlanSamples(plain.Settings, clip);
        var fine = await QualitySearch.ProbeAsync(plain, whole, 16, QualityMetric.Ssim, work, Run, CancellationToken.None);
        var coarse = await QualitySearch.ProbeAsync(plain, whole, 40, QualityMetric.Ssim, work, Run, CancellationToken.None);
        Assert.True(fine!.Score > coarse!.Score + 1, $"{fine.Score} / {coarse.Score}");
        Assert.True(fine.Bytes > coarse.Bytes);
    }

    /// <summary>
    /// Her kare kendi karşılığıyla karşılaştırılmalıdır. Kaynak ile örnek farklı kapsayıcıdaysa zaman damgaları farklı
    /// yuvarlanır (MKV milisaniyeye, MP4 tam değere); damgalar olduğu gibi eşleştirilirse karelerin bir bölümü bir
    /// önceki kareyle karşılaştırılır ve puan çöker. Buradaki klipte her kare bambaşka bir kumla kaplıdır: hiza
    /// doğruysa neredeyse kayıpsız kodlamada puan 98 dolayındadır, kareler kaydığında 40 ile 92 arasına düşer
    /// (düzeltmeden önce bu 30 durumun 13'ünde öyleydi).
    /// </summary>
    [FactIfFFmpeg]
    public async Task Every_frame_is_compared_with_its_own_counterpart()
    {
        const string picture = "testsrc2=s=320x180:d=3,noise=alls=25:allf=t";
        string[] encode = ["-c:v", "libx264", "-preset", "ultrafast", "-crf", "6", "-pix_fmt", "yuv420p"];
        var mkv = Path.Combine(_dir, "hiza.mkv");
        var broadcast = Path.Combine(_dir, "hiza 29,97.mp4");
        var late = Path.Combine(_dir, "hiza geç başlayan.mp4");
        await Gen(["-f", "lavfi", "-i", picture.Replace(":d=3", ":r=30:d=3"), .. encode, mkv]);
        await Gen(["-f", "lavfi", "-i", picture.Replace(":d=3", ":r=30000/1001:d=3"), .. encode, broadcast]);
        // Görüntü sesten 20 ms (0,6 kare) sonra başlar: telefon ve ekran kayıtlarında sık görülür.
        await Gen(["-itsoffset", "0.02", "-f", "lavfi", "-i", picture.Replace(":d=3", ":r=30:d=3"), "-f", "lavfi", "-i", "sine=f=440:d=3",
                   .. encode, "-c:a", "aac", late]);

        var probe = new MediaProbe(_locator);
        var catalog = await EncoderCatalog.DetectAsync(_locator.FFmpeg!, CancellationToken.None);
        var work = Directory.CreateDirectory(Path.Combine(_dir, "hiza")).FullName;
        var scores = new List<string>();

        foreach (var source in new[] { mkv, broadcast, late })
        {
            var media = await probe.ProbeAsync(source, CancellationToken.None);
            foreach (var container in new[] { Container.Mp4, Container.Mkv })
            {
                var cases = new (string Name, Action<EncodeSettings> Configure)[]
                {
                    ("baştan sona", _ => { }),
                    // Kesim iki karenin arasına düşer: ilk kare kesim anından 0,15 ve 0,85 kare sonradır.
                    ("kare arasından kesik", s => { s.TrimStart = 1.005; s.TrimEnd = 2.8; }),
                    ("kareden hemen önce kesik", s => { s.TrimStart = 0.995; s.TrimEnd = 2.8; }),
                    ("iki kat hızlı", s => s.Speed = 2),
                    ("kare hızı yarıya", s => s.Picture.MaxFps = 15),
                };
                foreach (var (name, configure) in cases)
                {
                    var request = Request(media, Settings(s => { s.Container = container; configure(s); }), catalog);
                    var samples = QualitySearch.PlanSamples(request.Settings, media);
                    var log = new List<string>();
                    var result = await QualitySearch.ProbeAsync(request, samples, 12, QualityMetric.Ssim, work, Run, CancellationToken.None, log.Add);
                    var label = $"{Path.GetFileName(source)} → {container}, {name}";
                    Assert.True(result is not null, $"{label}: {string.Join(" | ", log)}");
                    scores.Add(string.Create(CultureInfo.InvariantCulture, $"{label}: {result.Score:0.0}"));
                    Assert.True(result.Score > 95, string.Join("\n", scores));
                }
            }
        }
    }

    [FactIfFFmpeg]
    public async Task Target_quality_searches_first_and_then_encodes_with_the_value_it_found()
    {
        var probe = new MediaProbe(_locator);
        var catalog = await EncoderCatalog.DetectAsync(_locator.FFmpeg!, CancellationToken.None);
        var clip = await probe.ProbeAsync(_clip, CancellationToken.None);

        // Hedef, bu klibin eğrisinin ortasından seçilir: ne ilk denemede tutar ne de ulaşılmazdır.
        var reference = Request(clip, Settings(), catalog);
        var whole = QualitySearch.PlanSamples(reference.Settings, clip);
        var work = Directory.CreateDirectory(Path.Combine(_dir, "eğri")).FullName;
        var fine = await QualitySearch.ProbeAsync(reference, whole, 16, QualityMetric.Ssim, work, Run, CancellationToken.None);
        var coarse = await QualitySearch.ProbeAsync(reference, whole, 38, QualityMetric.Ssim, work, Run, CancellationToken.None);
        var target = Math.Round((fine!.Score + coarse!.Score) / 2, 1);

        var single = Job("hedef", [_clip], s => s.Video.TargetVmaf = target);
        var trimmed = Job("kesik", [_long], s => { s.Video.TargetVmaf = target; s.TrimStart = 1; s.TrimEnd = 23; s.Picture.MaxHeight = 120; });
        var joined = Job("birlesik", [_partA, _partB], s => s.Video.TargetVmaf = target);
        var engine = Engine(catalog, _ => QualityMetric.Ssim);

        await engine.RunAsync([single, trimmed, joined], Options);

        AssertCompleted(single);
        var (quality, score, probes) = Chosen(single);
        Assert.InRange(quality, 16, 37);
        Assert.True(score >= target, $"hedef {target}, bulunan {score}");
        Assert.InRange(probes, 2, QualitySearch.MaxProbes);
        // Asıl kodlama bulunan değerle yapıldı; iş başlamadan önceki ayar (20) değişmedi.
        Assert.Contains($"-crf {quality} ", single.Command.Replace("\n  ", " ") + " ");
        Assert.Equal(20, single.Settings.Video.Quality);
        Assert.Equal($"libx264 · CRF {quality}", single.EncoderUsed);
        Assert.Contains($"Hedef SSIM×100 {target:0.#}: videodan 1 örnek (6 sn)", single.LogText);
        Assert.Contains("Görüntü yaklaşık", single.LogText);
        var output = await probe.ProbeAsync(single.OutputPath!, CancellationToken.None);
        Assert.Equal(6, output.Duration.TotalSeconds, 0.3);
        Assert.Single(output.Audio);                       // örnekler sessizdi, asıl çıktı değil
        Assert.Empty(LeftoverWorkDirs(single));

        AssertCompleted(trimmed);
        Assert.Contains("videodan 2 örnek (16 sn)", trimmed.LogText);
        Assert.Contains($"-crf {Chosen(trimmed).Quality} ", trimmed.Command.Replace("\n  ", " ") + " ");
        var t = await probe.ProbeAsync(trimmed.OutputPath!, CancellationToken.None);
        Assert.Equal(22, t.Duration.TotalSeconds, 0.5);
        Assert.Equal(120, t.PrimaryVideo!.Height);

        AssertCompleted(joined);
        Assert.Contains("Seçilen kalite: CRF", joined.LogText);
        var j = await probe.ProbeAsync(joined.OutputPath!, CancellationToken.None);
        Assert.Equal(6, j.Duration.TotalSeconds, 0.4);
        Assert.Empty(LeftoverWorkDirs(joined));
    }

    [FactIfFFmpeg]
    public async Task Without_a_way_to_measure_the_job_still_runs_with_the_quality_level()
    {
        var catalog = await EncoderCatalog.DetectAsync(_locator.FFmpeg!, CancellationToken.None);
        var noVmaf = Job("olcumsuz", [_clip]);
        var broken = Job("bozuk", [_clip], s => s.Video.Quality = 30);
        var unreachable = Job("ulasilmaz", [_clip], s => s.Video.TargetVmaf = 99);

        await Engine(catalog, _ => null).RunAsync([noVmaf], Options);
        await Engine(catalog, _ => new QualityMetric("Olmayan ölçü", "boyle_bir_filtre_yok", _ => null)).RunAsync([broken], Options);
        // SSIM×100 bu kumlu klipte hiçbir ayarda 99'a çıkmaz.
        await Engine(catalog, _ => QualityMetric.Ssim).RunAsync([unreachable], Options);

        AssertCompleted(noVmaf);
        Assert.Contains("libvmaf", noVmaf.LogText);
        Assert.Contains("(CRF 20) kullanılacak", noVmaf.LogText);
        Assert.Contains("-crf 20", noVmaf.Command);
        Assert.Equal("libx264", noVmaf.EncoderUsed);

        AssertCompleted(broken);
        Assert.Contains("Olmayan ölçü ölçülemedi", broken.LogText);
        Assert.Contains("Kalite ölçülemedi", broken.LogText);
        Assert.Contains("-crf 30", broken.Command);
        Assert.Empty(LeftoverWorkDirs(broken));

        AssertCompleted(unreachable);
        Assert.Contains("ulaşılamadı", unreachable.LogText);
        Assert.Contains("-crf 12", unreachable.Command);      // ölçeğin en iyi görüntü veren ucu
    }

    [FactIfFFmpeg]
    public async Task Stopping_a_job_during_the_search_leaves_nothing_behind()
    {
        var catalog = await EncoderCatalog.DetectAsync(_locator.FFmpeg!, CancellationToken.None);
        var job = Job("iptal", [_long], s => { s.Video.TargetVmaf = 99; s.Video.Speed = SpeedPreset.Slow; });
        var engine = Engine(catalog, _ => QualityMetric.Ssim);

        var run = engine.RunAsync([job], Options);
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (job.Phase?.StartsWith("Kalite aranıyor", StringComparison.Ordinal) != true && !run.IsCompleted && DateTime.UtcNow < deadline)
            await Task.Delay(20);
        Assert.StartsWith("Kalite aranıyor", job.Phase);
        engine.CancelJob(job);
        await run;

        Assert.Equal(JobStatus.Canceled, job.Status);
        Assert.Null(job.Phase);
        Assert.Empty(LeftoverWorkDirs(job));
        Assert.False(Directory.Exists(Path.Combine(_dir, "Çıktı")) && Directory.GetFiles(Path.Combine(_dir, "Çıktı")).Length > 0);
    }

    [FactIfVmaf]
    public async Task Real_vmaf_measurement_picks_a_quality_value()
    {
        var catalog = await EncoderCatalog.DetectAsync(_locator.FFmpeg!, CancellationToken.None);
        Assert.True(catalog.CanMeasureVmaf);
        var job = Job("vmaf", [_clip], s => s.Video.TargetVmaf = 85);
        var engine = new BatchEngine(_locator, new MediaProbe(_locator), () => catalog);

        await engine.RunAsync([job], Options);

        AssertCompleted(job);
        Assert.Contains("Hedef VMAF 85", job.LogText);
        var (quality, score, _) = Chosen(job);
        Assert.InRange(quality, 12, 40);
        Assert.InRange(score, 85, 100);
        Assert.Contains($"-crf {quality} ", job.Command.Replace("\n  ", " ") + " ");
    }
}
