using System.Globalization;
using System.Text.RegularExpressions;
using FFmpegBatchGui.Core.Models;

namespace FFmpegBatchGui.Core.Transcoding;

/// <summary>Bir kodlayıcının kalite ayarı: adı ve aramanın gezeceği aralık. Küçük sayı daha iyi görüntü, büyük sayı daha küçük dosyadır.</summary>
public sealed record QualityScale(string Label, int Best, int Worst)
{
    /// <summary>Kalite ayarı olmayan kodlayıcılarda (ProRes, FFV1, kopyalama…) null.</summary>
    public static QualityScale? For(ResolvedEncoder? encoder) => encoder switch
    {
        null => null,
        { Name: "libx264" or "libx265" } => new("CRF", 12, 40),
        { Name: "libsvtav1" or "libaom-av1" } => new("CRF", 16, 56),
        { Name: "libvpx-vp9" } => new("CRF", 14, 54),
        // AMF'nin AV1 kodlayıcısında QP 0–255 arasındadır; diğerlerinde 0–51.
        { Name: "av1_amf" } => new("QP", 40, 200),
        { Backend: EncoderBackend.Nvenc } => new("CQ", 14, 44),
        { Backend: EncoderBackend.Qsv } => new("ICQ", 14, 44),
        { Backend: EncoderBackend.Amf } => new("QP", 14, 44),
        _ => null
    };
}

/// <summary>Kaynağın, kalite denemelerinde kodlanacak kısa bir bölümü (kaynağın saniyeleriyle).</summary>
public sealed record SampleWindow(double Start, double Duration);

/// <summary>Bir kalite değerinin denemesi: örneklerin ortalama puanı ve tuttukları yer.</summary>
public sealed record QualityProbe(int Quality, double Score, long Bytes);

/// <param name="Reached">Hedef puan tutturuldu mu? Tutturulamadıysa <paramref name="Quality"/> denenenlerin en iyi görüntü verenidir.</param>
public sealed record QualitySearchResult(int Quality, double Score, bool Reached, long Bytes, IReadOnlyList<QualityProbe> Probes);

/// <summary>
/// İki görüntüyü karşılaştıran filtre ve çıktısından puanı okuyan işlev. Filtre ilk girişte kodlanmış örneği,
/// ikincide kaynağı bekler.
/// </summary>
public sealed partial record QualityMetric(string Name, string Filter, Func<string, double?> Parse)
{
    /// <summary>Netflix'in VMAF ölçüsü (0–100). ffmpeg'in libvmaf ile derlenmiş olması gerekir.</summary>
    public static QualityMetric Vmaf(int threads) =>
        new("VMAF", "libvmaf=shortest=1:n_threads=" + Math.Max(1, threads).ToString(CultureInfo.InvariantCulture), ParseVmaf);

    /// <summary>
    /// SSIM'in 100 ile çarpılmışı. VMAF ile aynı ölçek değildir ve arayüzde sunulmaz; ölçüm zincirini libvmaf'sız
    /// bir ffmpeg ile sınayabilmek için vardır (her derlemede bulunur).
    /// </summary>
    public static QualityMetric Ssim { get; } = new("SSIM×100", "ssim=shortest=1", ParseSsim);

    /// <summary>Bu ffmpeg ile kalite ölçülebiliyorsa kullanılacak ölçü; ölçülemiyorsa null.</summary>
    public static QualityMetric? BestFor(EncoderCatalog catalog) =>
        catalog.CanMeasureVmaf ? Vmaf(Math.Min(Environment.ProcessorCount, 16)) : null;

    [GeneratedRegex(@"VMAF score:\s*([0-9]+(?:\.[0-9]+)?)")]
    private static partial Regex VmafRegex();

    [GeneratedRegex(@"SSIM .*\bAll:\s*([0-9]+(?:\.[0-9]+)?)")]
    private static partial Regex SsimRegex();

    /// <summary>"[Parsed_libvmaf_4 @ 0x…] VMAF score: 93.412345" satırındaki puan.</summary>
    public static double? ParseVmaf(string stderr) => Last(VmafRegex(), stderr, 1);

    /// <summary>"[Parsed_ssim_4 @ 0x…] SSIM Y:0.98 (17.1) U:… All:0.985123 (18.27)" satırındaki All değeri × 100.</summary>
    public static double? ParseSsim(string stderr) => Last(SsimRegex(), stderr, 100);

    private static double? Last(Regex pattern, string text, double scale)
    {
        var matches = pattern.Matches(text);
        if (matches.Count == 0) return null;
        return double.TryParse(matches[^1].Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value)
            ? value * scale
            : null;
    }
}

/// <summary>ffmpeg'i verilen argümanlarla çalıştırıp çıkış kodunu ve stderr'i döndürür. Süreci kuyruk motoru yönetir (duraklatma, iptal).</summary>
public delegate Task<(int ExitCode, string Stderr)> ToolRunner(IReadOnlyList<string> args, CancellationToken ct);

/// <summary>
/// "Hedef kalite": kullanıcı bir CRF sayısı yerine görmek istediği kaliteyi (VMAF puanı) söyler; hangi CRF'nin o
/// puanı verdiği ise videodan videoya değişir (çizgi film 30'da, kumlu bir gece çekimi 20'de aynı puanı alır).
/// Burada kaynağın birkaç kısa örneği farklı kalite değerleriyle kodlanır, her biri kaynakla karşılaştırılıp
/// puanlanır ve hedefi tutturan <b>en küçük dosyayı veren</b> değer bulunur. Asıl kodlama o değerle yapılır.
/// </summary>
public static class QualitySearch
{
    public const double DefaultTarget = 93;
    public const double MinTarget = 70;
    public const double MaxTarget = 99;

    /// <summary>Bir örneğin uzunluğu (sn). Kısa örnek hızlıdır ama açılıştaki anahtar kare sonucu olduğundan iyi gösterir.</summary>
    public const double SampleSeconds = 8;
    public const int MaxSamples = 6;
    /// <summary>Bundan kısa videolarda örnek alınmaz; tamamı denenir.</summary>
    public const double WholeClipSeconds = 20;
    /// <summary>En çok kaç kalite değeri denenir.</summary>
    public const int MaxProbes = 7;
    /// <summary>Hedefin bu kadar üstündeki sonuç "tam isabet" sayılır ve arama biter.</summary>
    public const double Tolerance = 0.5;

    /// <summary>
    /// Denenecek bölümler: videonun dönüştürülecek kısmına eşit aralıklarla yayılır (her 10 dakikaya bir tane, en az iki,
    /// en çok altı). Baştaki jenerik ve sondaki yazılar tek başına örnek olmasın diye uçlardan boşluk bırakılır.
    /// </summary>
    public static IReadOnlyList<SampleWindow> PlanSamples(EncodeSettings s, MediaInfo media)
    {
        var total = media.Duration.TotalSeconds;
        var start = Math.Clamp(s.TrimStart ?? 0, 0, Math.Max(0, total));
        var end = s.TrimEnd is > 0 ? Math.Min(s.TrimEnd.Value, total) : total;
        var range = end - start;
        if (!(range >= 0.5)) return [];
        if (range <= WholeClipSeconds) return [new SampleWindow(Round(start), Round(range))];

        var count = Math.Clamp((int)Math.Ceiling(range / 600) + 1, 2, MaxSamples);
        // Örnekler aralığın en çok dörtte üçünü kaplasın; yoksa aralarında boşluk kalmaz.
        count = Math.Max(1, Math.Min(count, (int)(range * 0.75 / SampleSeconds)));
        var gap = (range - count * SampleSeconds) / (count + 1);
        return Enumerable.Range(0, count)
            .Select(i => new SampleWindow(Round(start + gap * (i + 1) + SampleSeconds * i), SampleSeconds))
            .ToList();
    }

    /// <summary>
    /// Bir örneği verilen kalite değeriyle kodlayan iş: asıl işin ayarlarının kopyası, yalnızca o bölüme kesilmiş,
    /// sessiz ve sabit kalitede. Filtreler ve kodlayıcı seçenekleri asıl kodlamadakiyle birebir aynıdır; çünkü
    /// komutu yine <see cref="ArgumentBuilder"/> üretir.
    /// </summary>
    public static BuildRequest SampleRequest(BuildRequest job, SampleWindow window, int quality, string output)
    {
        var s = job.Settings.Clone();
        s.TrimStart = window.Start > 0 ? window.Start : null;
        s.TrimEnd = window.Start + window.Duration;
        // Karartma örneği siyaha boğar; üstelik süresi bütün videoya göre verilmiştir.
        s.FadeIn = 0;
        s.FadeOut = 0;
        s.Video.RateControl = RateControl.ConstantQuality;
        s.Video.Quality = quality;
        s.Audio.Codec = AudioCodec.None;
        // Yakılan altyazı görüntünün parçasıdır ve kalır; kopyalanan altyazıların puana etkisi yoktur.
        if (s.Subtitles.Mode == SubtitleMode.Keep) s.Subtitles.Mode = SubtitleMode.Drop;
        s.Metadata.KeepMetadata = false;
        s.Metadata.KeepChapters = false;
        s.Metadata.FastStart = false;
        return job with
        {
            Settings = s,
            OutputPath = output,
            Pass = 0,
            PassLogFile = null,
            Loudness = null,
            SidecarSubtitle = s.Subtitles.Mode == SubtitleMode.BurnIn ? job.SidecarSubtitle : null,
            FrameGrid = job.Media.PrimaryVideo is { } v ? ArgumentBuilder.OutputFps(s, v) : null
        };
    }

    /// <summary>
    /// Kodlanmış örneği kaynağın aynı bölümüyle karşılaştıran komut. Kaynak, örnekle aynı filtrelerden (kırpma, ölçek,
    /// gürültü azaltma…) geçirilir; böylece puan yalnızca kodlayıcının kaybını ölçer, ölçeklemenin ya da kırpmanın
    /// farkını değil.
    /// <para>
    /// Kareler zaman damgasıyla eşleşir ve kapsayıcılar damgayı farklı yuvarlar: MKV milisaniyeye yuvarlar (33, 67, 100),
    /// MP4 tam değeri saklar (33,33 · 66,67). Olduğu gibi karşılaştırılırsa her üç kareden biri bir önceki kareyle
    /// eşleşir ve puan olduğundan çok düşük çıkar. Bu yüzden iki taraf da sıfırdan başlayan aynı kare ızgarasına
    /// (<see cref="BuildRequest.FrameGrid"/>) oturtulur; örnek zaten o ızgarada kodlanmıştır.
    /// </para>
    /// </summary>
    /// <param name="sample"><see cref="SampleRequest"/>'in ürettiği iş.</param>
    public static List<string> MeasureArgs(BuildRequest sample, SampleWindow window, string distorted, QualityMetric metric)
    {
        var s = sample.Settings;
        var m = sample.Media;
        var v = m.PrimaryVideo!;
        var a = new List<string> { "-i", distorted };

        a.AddRange(ArgSplitter.Split(s.Custom.InputArgs));
        if (m.IsMerged) a.AddRange(["-f", "concat", "-safe", "0"]);
        if (window.Start > 0) a.AddRange(["-ss", F(window.Start)]);
        a.AddRange(["-t", F(window.Duration), "-i", m.IsMerged ? sample.ConcatList ?? ArgumentBuilder.ConcatListPlaceholder : m.Path]);

        var geo = PictureGeometry.Compute(s, v, sample.Crop);
        var (w, h) = ComparisonSize(geo.Width, geo.Height);
        var grid = "setpts=PTS-STARTPTS,fps=" + ArgumentBuilder.RateText(sample.FrameGrid ?? ArgumentBuilder.OutputFps(s, v));
        // İki girişin boyutu ve piksel biçimi aynı olmak zorundadır; kodlayıcı kaynağı 8-bit'e indirmiş olabilir.
        var size = string.Create(CultureInfo.InvariantCulture,
            $"scale={w}:{h}:flags=bicubic,format={(s.Video.TenBit ? "yuv420p10le" : "yuv420p")}");
        var source = $"1:{v.Index.ToString(CultureInfo.InvariantCulture)}";
        // Örnek isteğinin zinciri ızgarayı kendisi kurar (başta sıfırlama, sonda fps); başka bir istek gelirse burada kurulur.
        var reference = ArgumentBuilder.VideoFilterChain(sample, source) is { } chain
            ? (sample.FrameGrid is null ? chain + "," + grid : chain)
            : $"[{source}]" + grid;

        a.AddRange(["-filter_complex", $"[0:v]{grid},{size}[d];{reference},{size}[r];[d][r]{metric.Filter}", "-an", "-sn", "-f", "null", "-"]);
        return a;
    }

    /// <summary>
    /// Karşılaştırmanın yapılacağı boyut. VMAF'ın varsayılan modeli 1080p bir ekranı varsayar: küçük çıktılar (480p, 720p)
    /// tam ekran izlenir gibi büyütülerek ölçülür, yoksa küçük görüntüdeki kusurlar olduğundan az sayılır.
    /// </summary>
    public static (int Width, int Height) ComparisonSize(int width, int height)
    {
        if (width <= 0 || height <= 0) return (1920, 1080);
        if (width >= 1728 || height >= 972) return (width & ~1, height & ~1);
        var factor = Math.Min(1920.0 / width, 1080.0 / height);
        return ((int)Math.Round(width * factor) & ~1, (int)Math.Round(height * factor) & ~1);
    }

    /// <summary>Bütün örnekleri verilen kalite değeriyle kodlar ve puanlar. Bir adım başarısız olursa null (arama bırakılır).</summary>
    public static async Task<QualityProbe?> ProbeAsync(BuildRequest job, IReadOnlyList<SampleWindow> samples, int quality, QualityMetric metric,
        string workDir, ToolRunner run, CancellationToken ct, Action<string>? log = null)
    {
        var extension = EncodeSettings.ExtensionFor(job.Settings.Container);
        double weighted = 0, seconds = 0;
        long bytes = 0;

        for (var i = 0; i < samples.Count; i++)
        {
            var window = samples[i];
            var file = Path.Combine(workDir, string.Create(CultureInfo.InvariantCulture, $"q{quality}_{i}{extension}"));
            try
            {
                var sample = SampleRequest(job, window, quality, file);
                var (encodeCode, encodeLog) = await run(ArgumentBuilder.Build(sample), ct).ConfigureAwait(false);
                if (encodeCode != 0 || !File.Exists(file))
                {
                    log?.Invoke(Loc.T("Örnek kodlanamadı: ") + LastLine(encodeLog));
                    return null;
                }

                var (measureCode, measureLog) = await run(MeasureArgs(sample, window, file, metric), ct).ConfigureAwait(false);
                if (measureCode != 0 || metric.Parse(measureLog) is not { } score)
                {
                    log?.Invoke(Loc.T("{0} ölçülemedi: ", metric.Name) + LastLine(measureLog));
                    return null;
                }

                weighted += score * window.Duration;
                seconds += window.Duration;
                bytes += new FileInfo(file).Length;
            }
            finally
            {
                try { if (File.Exists(file)) File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
        return seconds > 0 ? new QualityProbe(quality, weighted / seconds, bytes) : null;
    }

    /// <summary>
    /// Hedef puanı tutturan en büyük kalite sayısını (en küçük dosyayı) arar. Puan kalite sayısı büyüdükçe düşer ve
    /// orta bölgede neredeyse doğrusaldır; bu yüzden ikiye bölmek yerine eldeki iki noktadan geçen doğruyla tahmin
    /// edilir. Çoğu videoda 3–4 denemede biter.
    /// </summary>
    /// <param name="start">İlk denenecek değer (kullanıcının "kalite seviyesi" iyi bir başlangıçtır).</param>
    /// <param name="measure">Bir kalite değerini deneyip puanını döndürür; ölçülemediyse null.</param>
    /// <returns>Hiç ölçüm yapılamadıysa null.</returns>
    public static async Task<QualitySearchResult?> FindAsync(QualityScale scale, double target, int start,
        Func<int, CancellationToken, Task<QualityProbe?>> measure, CancellationToken ct, int maxProbes = MaxProbes, double tolerance = Tolerance)
    {
        var probes = new List<QualityProbe>();
        int? next = Math.Clamp(start, scale.Best, scale.Worst);

        while (next is { } quality && probes.Count < maxProbes)
        {
            ct.ThrowIfCancellationRequested();
            var probe = await measure(quality, ct).ConfigureAwait(false);
            if (probe is null) break;
            probes.Add(probe);
            next = Next(scale, target, tolerance, probes);
        }

        if (probes.Count == 0) return null;
        if (probes.Where(p => p.Score >= target).MaxBy(p => p.Quality) is { } good)
            return new QualitySearchResult(good.Quality, good.Score, true, good.Bytes, probes);
        // Hedefe ulaşılamadı: denenenlerin en iyi görüntü vereni hedefe en yakın olandır.
        var closest = probes.MinBy(p => p.Quality)!;
        return new QualitySearchResult(closest.Quality, closest.Score, false, closest.Bytes, probes);
    }

    /// <summary>Sıradaki denenecek değer; aranacak bir şey kalmadıysa null.</summary>
    private static int? Next(QualityScale scale, double target, double tolerance, List<QualityProbe> probes)
    {
        var span = scale.Worst - scale.Best;
        // Tek nokta varken eğim bilinmez: x264'te CRF başına kabaca 1 puan, daha geniş ölçeklerde orantılı olarak daha az.
        var typicalSlope = -28.0 / Math.Max(1, span);
        var maxJump = Math.Max(2, span / 3);

        var good = probes.Where(p => p.Score >= target).MaxBy(p => p.Quality);
        if (good is null)
        {
            var best = probes.MinBy(p => p.Quality)!;
            if (best.Quality <= scale.Best) return null;
            var down = (target - best.Score) / -Slope(probes, best, typicalSlope);
            return Math.Max(scale.Best, best.Quality - Math.Clamp((int)Math.Ceiling(down), 1, maxJump));
        }

        if (good.Score - target <= tolerance || good.Quality >= scale.Worst) return null;
        // Ölçüm gürültüsü sırayı bozabilir; yalnızca yeterli olanın ötesindeki yetersiz deneme sınır sayılır.
        var bad = probes.Where(p => p.Score < target && p.Quality > good.Quality).MinBy(p => p.Quality);
        if (bad is null)
        {
            var up = (good.Score - target) / -Slope(probes, good, typicalSlope);
            return Math.Min(scale.Worst, good.Quality + Math.Clamp((int)Math.Round(up), 1, maxJump));
        }

        if (bad.Quality - good.Quality <= 1) return null;
        var crossing = good.Quality + (good.Score - target) * (bad.Quality - good.Quality) / (good.Score - bad.Score);
        return Math.Clamp((int)Math.Floor(crossing), good.Quality + 1, bad.Quality - 1);
    }

    /// <summary>Verilen noktanın en yakın komşusuyla arasındaki eğim (kalite sayısı başına puan). Güvenilmezse tipik eğim.</summary>
    private static double Slope(List<QualityProbe> probes, QualityProbe at, double typical)
    {
        var neighbour = probes.Where(p => p.Quality != at.Quality).MinBy(p => Math.Abs(p.Quality - at.Quality));
        if (neighbour is null) return typical;
        var slope = (neighbour.Score - at.Score) / (neighbour.Quality - at.Quality);
        // Doymuş bölgede (VMAF 99 civarı) ya da gürültüde eğim sıfıra yaklaşır; bölme anlamsız büyük adımlar üretir.
        return slope < -0.02 ? slope : typical;
    }

    /// <summary>Örneklerin tuttuğu yerden, bütün videonun (dönüştürülecek kısmının) görüntüsünün kaç bayt tutacağı tahmini.</summary>
    public static long EstimateVideoBytes(QualitySearchResult result, IReadOnlyList<SampleWindow> samples, EncodeSettings s, MediaInfo media)
    {
        var sampled = samples.Sum(x => x.Duration);
        if (sampled <= 0) return 0;
        var total = media.Duration.TotalSeconds;
        var start = Math.Clamp(s.TrimStart ?? 0, 0, Math.Max(0, total));
        var end = s.TrimEnd is > 0 ? Math.Min(s.TrimEnd.Value, total) : total;
        return (long)(result.Bytes * Math.Max(0, end - start) / sampled);
    }

    internal static string LastLine(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? Loc.T("ffmpeg bir açıklama yazmadı");

    private static double Round(double seconds) => Math.Round(seconds, 3);
    private static string F(double d) => d.ToString("0.###", CultureInfo.InvariantCulture);
}
