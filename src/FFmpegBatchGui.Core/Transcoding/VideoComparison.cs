using System.Globalization;
using FFmpegBatchGui.Core.Models;

namespace FFmpegBatchGui.Core.Transcoding;

/// <summary>
/// Karşılaştırılacak ikili: kaynak ve ondan üretilmiş video (bitmiş çıktının tamamı ya da şimdi kodlanmış bir bölüm).
/// Anlar çıktının zaman çizgisiyle verilir: 0, dönüştürülen aralığın başıdır; hız değişmişse süre de değişmiştir.
/// </summary>
/// <param name="Job">Çıktıyı üreten iş (<see cref="SettingsNormalizer"/>'dan geçmiş ayarlarla).</param>
/// <param name="File">Üretilmiş video.</param>
/// <param name="Offset">Dosyanın başladığı an (sn): çıktının tamamında 0, bir bölümde bölümün başı.</param>
/// <param name="Length">Dosyanın uzunluğu (sn).</param>
public sealed record ComparisonPair(BuildRequest Job, string File, double Offset, double Length)
{
    /// <summary>Kaynağın kaç kare kaydırılacağı; <see cref="VideoComparison.AlignAsync"/> ölçer.</summary>
    public int FrameShift { get; init; }
    public double End => Offset + Length;
}

/// <summary>Bir bölümün puanı.</summary>
public sealed record ComparisonScore(double Start, double Duration, double Score);

/// <summary>
/// Kaynak ile çıktıyı yan yana oynatan ve bölüm bölüm puanlayan komutlar.
/// <para>
/// İki videoyu iki ayrı oynatıcıyla eş zamanlı tutmak zordur (biri takılınca kayar). Burada tek bir ffmpeg ikisini
/// de çözer, aynı kare ızgarasına oturtur ve alt alta tek karede verir: üst yarı kaynak, alt yarı çıktı. İki yarı
/// aynı karenin parçası olduğundan birbirinden kayamaz.
/// </para>
/// </summary>
public static class VideoComparison
{
    /// <summary>Dönüştürme bitmeden karşılaştırılırken kodlanan bölümün uzunluğu (sn).</summary>
    public const double SegmentSeconds = 8;
    /// <summary>Oynatırken gösterilen en yüksek kare hızı.</summary>
    public const double MaxPlaybackFps = 30;
    public const int MaxScores = 20;

    /// <summary>Karşılaştırma yapılamıyorsa nedeni; yapılabiliyorsa null.</summary>
    public static string? Unavailable(BuildRequest job)
    {
        if (PreviewBuilder.Unavailable(job) is { } reason) return reason;
        var sources = job.Media.IsMerged ? job.Media.Parts.Select(p => p.Path) : [job.Media.Path];
        return sources.All(File.Exists) ? null : Loc.T("Kaynak dosya artık yerinde değil; karşılaştırılacak eski video bulunamadı.");
    }

    /// <summary>Çıktının süresi (sn): kesim ve hız dahil.</summary>
    public static double OutputSeconds(BuildRequest job) => TargetSizeCalculator.EffectiveDuration(job.Settings, job.Media).TotalSeconds;

    /// <summary>İşin ilerleme oranından, şu an çıktının neresinin kodlandığı (sn). İki geçişte her geçiş videoyu baştan gezer.</summary>
    public static double EncodingPosition(BuildRequest job, double progress)
    {
        var video = job.Settings.Video;
        var p = Math.Clamp(progress, 0, 1);
        if (video.TwoPass && video.UsesBitrate && job.Encoder?.Name is "libx264" or "libx265" or "libvpx-vp9")
            p = p < 0.5 ? p * 2 : (p - 0.5) * 2;
        return p * OutputSeconds(job);
    }

    /// <summary>Verilen anı içeren, şimdi kodlanacak bölüm; videonun sonuna taşmaz.</summary>
    public static (double Start, double Length) Segment(BuildRequest job, double position)
    {
        var total = OutputSeconds(job);
        var length = Math.Min(SegmentSeconds, total);
        // Onda bire yuvarlanır: hızla çarpılınca da komuta yazılan üç haneye sığar, bölümün başı kaynakta tam bilinir.
        return (Math.Floor(Math.Clamp(position, 0, Math.Max(0, total - length)) * 10) / 10, Math.Round(length, 3));
    }

    /// <summary>Bölümü asıl işin ayarlarıyla kodlayan istek.</summary>
    public static BuildRequest SegmentRequest(BuildRequest job, double start, double length, string output)
    {
        var speed = Speed(job);
        return PreviewBuilder.SampleRequest(job, new SampleWindow(Math.Round(Trim(job) + start * speed, 3), Math.Round(length * speed, 3)), output)
            // Kare ızgarası örnek ölçümü içindir; burada bölüm, asıl çıktının o yeri nasılsa öyle kodlanır.
            with { FrameGrid = null };
    }

    /// <summary>
    /// Bir tarafın ekrandaki boyutu: çıktının boyutu, sınırı aşıyorsa oranı korunarak küçültülmüş. Büyütülmez.
    /// </summary>
    public static (int Width, int Height) PanelSize(BuildRequest job, int maxWidth, int maxHeight)
    {
        var geo = PictureGeometry.Compute(job.Settings, job.Media.PrimaryVideo!, job.Crop);
        var (w, h) = geo is { Width: > 0, Height: > 0 } ? (geo.Width, geo.Height) : (1280, 720);
        var factor = Math.Min(1, Math.Min(maxWidth / (double)w, maxHeight / (double)h));
        return (Even(w * factor), Even(h * factor));
    }

    public static double PlaybackFps(BuildRequest job) => OutputFps(job) / PlaybackStep(job);

    /// <summary>Oynatırken kaç kareden biri gösterilir: 60 fps'te 2. İki taraf da aynı sıradaki kareleri atlar.</summary>
    private static int PlaybackStep(BuildRequest job) => Math.Max(1, (int)Math.Ceiling(OutputFps(job) / MaxPlaybackFps - 0.01));

    /// <summary>
    /// İki videoyu verilen andan başlayarak ham BGRA kareler halinde stdout'a yazan komut. Her karenin üst yarısı
    /// kaynak, alt yarısı çıktıdır; bir karenin boyutu genişlik × yükseklik × 2 × 4 bayttır.
    /// </summary>
    /// <param name="stillOnly">Yalnızca o andaki kare (duraklatılmış görüntü).</param>
    public static List<string> FrameArgs(ComparisonPair pair, double position, (int Width, int Height) size, bool stillOnly)
    {
        var job = pair.Job;
        var remaining = Math.Max(0.1, pair.End - position);
        // Duraklatılmışken hiçbir kare atlanmaz: kare kare ilerlenebilir.
        var step = stillOnly ? 1 : PlaybackStep(job);
        var (inputs, source, output) = Sides(pair, position, remaining, looks: false);
        var finish = (step > 1 ? $"framestep={Int(step)}," : "") + $"scale={Int(size.Width)}:{Int(size.Height)}:flags=bicubic,setsar=1,format=bgra";
        var a = new List<string> { "-hide_banner", "-nostats", "-loglevel", "error" };
        a.AddRange(inputs);
        a.AddRange(["-filter_complex", $"{source},{finish}[s];{output},{finish}[o];[s][o]vstack=shortest=1[v]", "-map", "[v]", "-an", "-sn"]);
        if (stillOnly) a.AddRange(["-frames:v", "1"]);
        a.AddRange(["-f", "rawvideo", "-pix_fmt", "bgra", "pipe:1"]);
        return a;
    }

    /// <summary>
    /// Bir bölümü puanlayan komut. Kaynak çıktının bütün filtrelerinden geçirilir; puan yalnızca kodlamanın kaybını
    /// ölçer (<see cref="QualitySearch.MeasureArgs"/> ile aynı yaklaşım).
    /// </summary>
    public static List<string> ScoreArgs(ComparisonPair pair, double start, double duration, QualityMetric metric)
    {
        var job = pair.Job;
        var geo = PictureGeometry.Compute(job.Settings, job.Media.PrimaryVideo!, job.Crop);
        return CompareArgs(pair, start, duration, metric, QualitySearch.ComparisonSize(geo.Width, geo.Height), looks: true);
    }

    private static List<string> CompareArgs(ComparisonPair pair, double start, double duration, QualityMetric metric, (int Width, int Height) size, bool looks)
    {
        var (inputs, source, output) = Sides(pair, start, duration, looks);
        var scale = $"scale={Int(size.Width)}:{Int(size.Height)}:flags=bicubic,setsar=1,format={(pair.Job.Settings.Video.TenBit ? "yuv420p10le" : "yuv420p")}";
        return [.. inputs, "-filter_complex", $"{output},{scale}[d];{source},{scale}[r];[d][r]{metric.Filter}", "-an", "-sn", "-f", "null", "-"];
    }

    /// <summary>
    /// Puanlanacak bölümler: kısa videonun tamamı, uzunun eşit aralıklarla seçilmiş üçer saniyesi. Karartılan
    /// başlangıç ve son dışarıda kalır; kaynak kararmadığı için oradaki puan kodlamayı anlatmazdı.
    /// </summary>
    public static IReadOnlyList<(double Start, double Duration)> PlanScores(ComparisonPair pair)
    {
        var s = pair.Job.Settings;
        var total = OutputSeconds(pair.Job);
        var from = Math.Max(pair.Offset, s.FadeIn);
        var to = Math.Min(pair.End, total - s.FadeOut);
        var range = to - from;
        if (!(range >= 0.3)) return [];
        var length = range <= 2 * MaxScores ? Math.Min(2, range) : 3;
        var count = Math.Clamp((int)Math.Floor(range / length + 1e-6), 1, MaxScores);
        var step = range / count;
        return Enumerable.Range(0, count)
            .Select(i => (Math.Round(from + step * i + (step - length) / 2, 3), Math.Round(length, 3)))
            .ToList();
    }

    /// <summary>Bölümleri sırayla puanlar; her puan ölçüldüğü anda bildirilir. Ölçülemeyen bölüm atlanır.</summary>
    public static async Task<IReadOnlyList<ComparisonScore>> ScoreAsync(ComparisonPair pair, QualityMetric metric, ToolRunner run,
        Action<ComparisonScore> onScore, CancellationToken ct)
    {
        var scores = new List<ComparisonScore>();
        foreach (var (start, duration) in PlanScores(pair))
        {
            ct.ThrowIfCancellationRequested();
            var (code, log) = await run(ScoreArgs(pair, start, duration, metric), ct).ConfigureAwait(false);
            if (code != 0 || metric.Parse(log) is not { } value) continue;
            var score = new ComparisonScore(start, duration, value);
            scores.Add(score);
            onScore(score);
        }
        return scores;
    }

    /// <summary>
    /// Kaynağın hangi karesinin çıktının hangi karesine denk geldiğini ölçer. Kesim iki kare arasına düştüğünde
    /// kapsayıcının zaman damgası bir kareye kadar kayabilir; hangi yöne kaydığı kapsayıcıya ve kare hızına bağlıdır.
    /// Bu yüzden varsayılmaz: bir saniyelik bölüm bir kare geri, aynı ve bir kare ileri konumda karşılaştırılır.
    /// Hareketsiz sahnede üçü de aynı çıkar; o zaman başka bir yere bakılır.
    /// </summary>
    public static async Task<ComparisonPair> AlignAsync(ComparisonPair pair, ToolRunner run, CancellationToken ct)
    {
        var size = PanelSize(pair.Job, 640, 640);
        var duration = Math.Min(1, pair.Length / 2);
        foreach (var at in new[] { 0.5, 0.25, 0.75 })
        {
            var start = pair.Offset + (pair.Length - duration) * at;
            var scores = await Task.WhenAll(new[] { 0, -1, 1 }.Select(async shift =>
            {
                var (code, log) = await run(CompareArgs(pair with { FrameShift = shift }, start, duration, QualityMetric.Ssim, size, looks: true), ct).ConfigureAwait(false);
                return (Shift: shift, Score: code == 0 ? QualityMetric.ParseSsim(log) : null);
            })).ConfigureAwait(false);
            var ranked = scores.Where(x => x.Score is not null).OrderByDescending(x => x.Score).ToList();
            if (ranked.Count < 2) continue;
            if (ranked[0].Score - ranked[1].Score >= 0.2) return pair with { FrameShift = ranked[0].Shift };
        }
        return pair;
    }

    /// <summary>
    /// Girişler (0: çıktı, 1: kaynak) ve iki tarafı da istenen kareden başlatıp aynı kare ızgarasına oturtan zincirler.
    /// <para>
    /// Kareler korunuyorsa iki taraf da kendi ilk karesinden sayılır; damgalar farklı yuvarlansa da sıra bozulmaz.
    /// Kare atılıyor ya da yineleniyorsa (hız, kare hızı sınırı) hangisinin atıldığı kaynağın damgasına bağlıdır:
    /// orada sayaç sıfırlanmaz, kaynak ızgaranın tam bir noktasından okunur ki asıl kodlamadaki kareler seçilsin
    /// (<see cref="LeadFrames"/>).
    /// </para>
    /// </summary>
    /// <param name="looks">Kaynak, görüntüyü değiştiren filtrelerden de (gürültü azaltma, filigran…) geçsin mi?</param>
    private static (List<string> Inputs, string Source, string Output) Sides(ComparisonPair pair, double position, double duration, bool looks)
    {
        var job = pair.Job;
        var m = job.Media;
        var v = m.PrimaryVideo!;
        var speed = Speed(job);
        var fps = OutputFps(job);
        var resampled = job.Settings.ChangesSpeed || v.FrameRate > fps + 0.01;

        // Kaydırma gereken çıktının ilk karesi atlanır: kesimden sonraki ilk damga ötekilerden farklı yuvarlanabilir.
        var frame = Math.Max(pair.FrameShift == 0 ? 0 : 1, Math.Round((position - pair.Offset) * fps));
        // Izgarada birkaç kare önceden başlanıp fazlası atılır; ötekinde çeyrek kare önceden başlamak yeter.
        var skip = resampled ? LeadFrames((int)frame, fps, speed) : 0;
        var at = resampled ? (frame - skip) / fps : Math.Max(0, (frame - 0.25) / fps);
        var source = Math.Max(0, Trim(job) + (pair.Offset + at + (resampled ? 0 : pair.FrameShift / fps)) * speed);
        duration += skip / fps;

        var sample = QualitySearch.SampleRequest(job, new SampleWindow(source, duration * speed), job.Settings.Video.Quality, "");
        // GIF'in palet filtreleri kodlamanın parçasıdır; kaynağa uygulanmaz.
        if (sample.Settings.Container == Container.Gif) sample.Settings.Container = Container.Mkv;
        if (resampled) sample = sample with { FrameGrid = null };
        if (!looks) sample = PreviewBuilder.ReferenceRequest(sample);

        var a = new List<string>();
        if (at > 0) a.AddRange(["-ss", F(at)]);
        a.AddRange(["-t", F(duration), "-i", pair.File]);
        a.AddRange(ArgSplitter.Split(job.Settings.Custom.InputArgs));
        if (m.IsMerged) a.AddRange(["-f", "concat", "-safe", "0"]);
        if (source > 0) a.AddRange(["-ss", F(source)]);
        a.AddRange(["-t", F(duration * speed), "-i", m.IsMerged ? job.ConcatList ?? ArgumentBuilder.ConcatListPlaceholder : m.Path]);

        var rate = ArgumentBuilder.RateText(fps);
        string Grid(int drop) => $"fps={rate}:start_time=0,trim=start_frame={Int(Math.Max(0, drop))},setpts=PTS-STARTPTS";
        // Zincir burada hiç boş olmaz: ya ızgarayı kendisi kurar ya da kare hızını değiştiren filtreyi taşır.
        var chain = ArgumentBuilder.VideoFilterChain(sample, $"1:{Int(v.Index)}")!;
        return (a, resampled ? chain + "," + Grid(skip + pair.FrameShift) : chain, "[0:v:0]" + (resampled ? Grid(skip) : $"setpts=PTS-STARTPTS,fps={rate}"));
    }

    /// <summary>
    /// İstenen kareden kaç kare önce okumaya başlanacağı: başlangıç kaynakta tam milisaniyeye denk gelmelidir. İki kat
    /// hızda kareler ızgaranın tam ortasına düşer ve hangisinin atılacağını damganın milisaniye yuvarlaması belirler;
    /// başlangıç milisaniyenin kesri kadar bile kaysa asıl kodlamadakinden başka kareler seçilir.
    /// </summary>
    private static int LeadFrames(int frame, double fps, double speed)
    {
        for (var lead = 2; lead < frame && lead <= 240; lead++)
        {
            var ms = (frame - lead) / fps * speed * 1000;
            if (Math.Abs(ms - Math.Round(ms)) < 1e-4) return lead;
        }
        return frame <= 240 ? frame : 2;
    }

    private static double Speed(BuildRequest job) => job.Settings.ChangesSpeed ? job.Settings.Speed : 1;
    private static double Trim(BuildRequest job) => Math.Round(Math.Max(0, job.Settings.TrimStart ?? 0), 3);
    private static double OutputFps(BuildRequest job) => ArgumentBuilder.OutputFps(job.Settings, job.Media.PrimaryVideo!);
    private static int Even(double value) => Math.Max(2, (int)Math.Round(value) & ~1);
    private static string F(double d) => d.ToString("0.######", CultureInfo.InvariantCulture);
    private static string Int(int i) => i.ToString(CultureInfo.InvariantCulture);
}
