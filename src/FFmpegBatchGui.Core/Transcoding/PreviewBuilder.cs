using System.Globalization;
using FFmpegBatchGui.Core.Models;

namespace FFmpegBatchGui.Core.Transcoding;

/// <summary>Önizlemenin iki karesi ve onları üreten örnek kodlamanın ölçüleri.</summary>
/// <param name="BeforePath">Kaynağın karesi (PNG), çıktıyla aynı kadrajda: kırpılmış, ölçeklenmiş, döndürülmüş.</param>
/// <param name="AfterPath">Aynı karenin seçili ayarlarla kodlanmış hali (PNG).</param>
/// <param name="Window">Kaynakta kodlanan bölüm.</param>
/// <param name="Frame">Örneğin kaçıncı karesinin gösterildiği (0'dan başlar).</param>
/// <param name="SampleBytes">Kodlanan örneğin boyutu (ses yok).</param>
/// <param name="SampleSeconds">Örneğin çıktıdaki süresi (hız değişikliği dahil).</param>
public sealed record PreviewFrames(string BeforePath, string AfterPath, SampleWindow Window, int Frame, long SampleBytes, double SampleSeconds)
{
    /// <summary>Bu sahnenin bu ayarlarla tuttuğu görüntü bit hızı (kbps).</summary>
    public double Kbps => SampleSeconds > 0 ? SampleBytes * 8 / SampleSeconds / 1000 : 0;
}

/// <summary>
/// "Bu ayarlarla görüntü nasıl olacak?" sorusunun cevabı: videonun istenen anının çevresinden iki saniyelik bir
/// örnek asıl işle aynı filtreler ve aynı kodlayıcı seçenekleriyle kodlanır; örneğin bir karesi ile kaynağın
/// aynı karesi yan yana gösterilmek üzere PNG olarak çıkarılır.
/// <para>
/// Kaynak karesi çıktının kadrajına getirilir (kırpma, ölçek, döndürme) ama görüntüyü değiştiren filtrelerden
/// (gürültü azaltma, ton eşleme, filigran, yakılan altyazı) geçirilmez: karşılaştırma hem o filtrelerin hem de
/// kodlamanın etkisini gösterir. İki kare, kalite ölçümündeki aynı kare ızgarası sayesinde birbirinin karşılığıdır.
/// </para>
/// </summary>
public static class PreviewBuilder
{
    /// <summary>Kodlanan örneğin uzunluğu (sn). Hız denetiminin oturması ve ara karelerin oluşması için birkaç kare yetmez.</summary>
    public const double SampleSeconds = 2;

    /// <summary>Bu iş için önizleme yapılamıyorsa nedeni; yapılabiliyorsa null.</summary>
    public static string? Unavailable(BuildRequest job)
    {
        if (job.Media.PrimaryVideo is null || job.Settings.Video.Codec == VideoCodec.None) return Loc.T("Bu dosyada ya da çıktıda görüntü yok.");
        if (job.Encoder is null) return Loc.T("Seçili codec için uygun kodlayıcı bulunamadı.");
        if (job.Encoder.Name == "copy") return Loc.T("Video yeniden kodlanmadan kopyalanıyor; görüntü kaynakla aynı kalır.");
        if (job.Media.Merge == MergeMode.Filter) return Loc.T("Farklı biçimdeki dosyalar birleştirilirken önizleme yapılamıyor.");
        if (Window(job.Settings, job.Media, 0) is null) return Loc.T("Video önizleme için çok kısa ya da süresi bilinmiyor.");
        return null;
    }

    /// <summary>
    /// İstenen anı ortalayan örnek penceresi; dönüştürülecek aralığın (kesim) dışına taşmaz. Ortalamak önemlidir:
    /// örneğin ilk karesi anahtar karedir ve sıradan karelerden daha iyi görünür, gösterilen kare ondan uzakta olmalı.
    /// </summary>
    /// <param name="position">Kaynaktaki an (sn).</param>
    public static SampleWindow? Window(EncodeSettings s, MediaInfo media, double position)
    {
        var total = media.Duration.TotalSeconds;
        var start = Math.Clamp(s.TrimStart ?? 0, 0, Math.Max(0, total));
        var end = s.TrimEnd is > 0 ? Math.Min(s.TrimEnd.Value, total) : total;
        if (!(end - start >= 0.2)) return null;
        var length = Math.Min(SampleSeconds, end - start);
        var from = Math.Clamp(position - length / 2, start, end - length);
        return new SampleWindow(Math.Round(from, 3), Math.Round(length, 3));
    }

    /// <summary>
    /// Örneği kodlayan iş. Kalite ölçümünün örneğiyle aynıdır (o bölüme kesilmiş, sessiz, kare ızgarasında), yalnızca
    /// hız denetimi asıl işteki gibi kalır: "hedef boyut" bütün videonun bit hızıyla, "hedef kalite" ise henüz
    /// ölçülmediği için "kalite seviyesi"ndeki değerle kodlanır.
    /// </summary>
    public static BuildRequest SampleRequest(BuildRequest job, SampleWindow window, string output)
    {
        var original = job.Settings.Video;
        var sample = QualitySearch.SampleRequest(job, window, original.Quality, output);
        var video = sample.Settings.Video;
        switch (original.RateControl)
        {
            case RateControl.AverageBitrate:
                video.RateControl = RateControl.AverageBitrate;
                break;
            case RateControl.TargetSize:
                // İki saniyelik örneğe "hedef boyut" verilseydi bit hızı o iki saniyeye göre hesaplanırdı.
                video.RateControl = RateControl.AverageBitrate;
                video.BitrateKbps = TargetSizeCalculator.VideoKbps(job.Settings, job.Media);
                break;
        }
        video.TwoPass = false;
        return sample;
    }

    /// <summary>Kaynak karesini çıkaran iş: örnekle aynı kadraj ve aynı kare ızgarası, görüntüyü değiştiren filtreler kapalı.</summary>
    public static BuildRequest ReferenceRequest(BuildRequest sample)
    {
        var s = sample.Settings.Clone();
        s.Picture.Deinterlace = DeinterlaceMode.Off;
        s.Picture.Denoise = DenoiseLevel.Off;
        s.Picture.Watermark.Path = "";
        s.Color.ToneMapToSdr = false;
        s.Custom.ExtraVideoFilter = "";
        s.Subtitles.Mode = SubtitleMode.Drop;
        // GIF'in palet filtreleri kodlamanın parçasıdır; kaynak karesine uygulanmaz.
        if (s.Container == Container.Gif) s.Container = Container.Mkv;
        return sample with { Settings = s, SidecarSubtitle = null };
    }

    /// <summary>Gösterilecek karenin örnekteki sırası: istenen ana denk gelen kare, örneğin sonuna taşmadan.</summary>
    public static int FrameIndex(BuildRequest sample, SampleWindow window, double position)
    {
        var s = sample.Settings;
        var fps = sample.FrameGrid ?? 30;
        var speed = s.ChangesSpeed ? s.Speed : 1;
        var frames = (int)Math.Floor(window.Duration / speed * fps);
        var wanted = (int)Math.Round((position - window.Start) / speed * fps);
        // Son kareler süre yuvarlamasıyla eksik çıkabilir; iki kare pay bırakılır.
        return Math.Clamp(wanted, 0, Math.Max(0, frames - 3));
    }

    /// <summary>Kodlanmış örnekten tek kare çıkaran komut.</summary>
    public static List<string> AfterFrameArgs(string sample, int frame, string png) =>
        ["-i", sample, "-map", "0:v:0", "-vf", $"select='eq(n,{Int(frame)})',format=rgb24", "-frames:v", "1", "-update", "1", png];

    /// <summary>Kaynaktan, örnekteki karenin karşılığını çıkaran komut.</summary>
    /// <param name="reference"><see cref="ReferenceRequest"/>'in ürettiği iş.</param>
    public static List<string> BeforeFrameArgs(BuildRequest reference, SampleWindow window, int frame, string png)
    {
        var s = reference.Settings;
        var m = reference.Media;
        var v = m.PrimaryVideo!;
        var a = new List<string>();
        a.AddRange(ArgSplitter.Split(s.Custom.InputArgs));
        if (m.IsMerged) a.AddRange(["-f", "concat", "-safe", "0"]);
        if (window.Start > 0) a.AddRange(["-ss", F(window.Start)]);
        a.AddRange(["-t", F(window.Duration), "-i", m.IsMerged ? reference.ConcatList ?? ArgumentBuilder.ConcatListPlaceholder : m.Path]);

        var chain = ArgumentBuilder.VideoFilterChain(reference, null);
        var pick = $"select='eq(n,{Int(frame)})',format=rgb24";
        a.AddRange(["-map", "0:" + Int(v.Index), "-vf", chain is null ? pick : chain + "," + pick, "-frames:v", "1", "-update", "1", png]);
        return a;
    }

    /// <summary>
    /// Örneği kodlar ve iki kareyi çıkarır. Başarısız olursa null döner ve nedeni <paramref name="log"/>'a yazar;
    /// örnek dosyası her durumda silinir, PNG'ler çağıranındır.
    /// </summary>
    /// <param name="job">Asıl işin isteği (<see cref="SettingsNormalizer"/>'dan geçmiş ayarlarla).</param>
    /// <param name="position">Kaynaktaki an (sn).</param>
    /// <param name="workDir">Var olan, yazılabilir bir klasör.</param>
    public static async Task<PreviewFrames?> RenderAsync(BuildRequest job, double position, string workDir, ToolRunner run,
        CancellationToken ct, Action<string>? log = null)
    {
        if (Unavailable(job) is { } reason)
        {
            log?.Invoke(reason);
            return null;
        }
        var window = Window(job.Settings, job.Media, position)!;
        var tag = Guid.NewGuid().ToString("N")[..8];
        var file = Path.Combine(workDir, $"ornek_{tag}{EncodeSettings.ExtensionFor(job.Settings.Container)}");
        var before = Path.Combine(workDir, $"kaynak_{tag}.png");
        var after = Path.Combine(workDir, $"cikti_{tag}.png");
        try
        {
            var sample = SampleRequest(job, window, file);
            ct.ThrowIfCancellationRequested();
            var (code, output) = await run(ArgumentBuilder.Build(sample), ct).ConfigureAwait(false);
            if (code != 0 || !File.Exists(file))
            {
                log?.Invoke(Loc.T("Örnek kodlanamadı: ") + QualitySearch.LastLine(output));
                return null;
            }

            var reference = ReferenceRequest(sample);
            var frame = FrameIndex(sample, window, position);
            // İstenen kare örnekte yoksa (çok kısa ya da kare hızı bilinmeyen dosya) ilk kare gösterilir.
            foreach (var index in frame > 0 ? new[] { frame, 0 } : [0])
            {
                // İptal edilen bir önizleme için yeni süreç başlatılmaz.
                ct.ThrowIfCancellationRequested();
                (code, output) = await run(AfterFrameArgs(file, index, after), ct).ConfigureAwait(false);
                if (code != 0 || !File.Exists(after)) continue;
                ct.ThrowIfCancellationRequested();
                (code, output) = await run(BeforeFrameArgs(reference, window, index, before), ct).ConfigureAwait(false);
                if (code != 0 || !File.Exists(before)) continue;

                var speed = sample.Settings.ChangesSpeed ? sample.Settings.Speed : 1;
                return new PreviewFrames(before, after, window, index, new FileInfo(file).Length, window.Duration / speed);
            }
            log?.Invoke(Loc.T("Önizleme karesi çıkarılamadı: ") + QualitySearch.LastLine(output));
            return null;
        }
        finally
        {
            try { if (File.Exists(file)) File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static string F(double d) => d.ToString("0.###", CultureInfo.InvariantCulture);
    private static string Int(int i) => i.ToString(CultureInfo.InvariantCulture);
}
