using System.Globalization;
using FFmpegBatchGui.Core.Models;

namespace FFmpegBatchGui.Core.Transcoding;

public sealed record BuildRequest
{
    public required MediaInfo Media { get; init; }
    /// <summary><see cref="SettingsNormalizer"/>'dan geçmiş ayarlar.</summary>
    public required EncodeSettings Settings { get; init; }
    public required ResolvedEncoder? Encoder { get; init; }
    public required string OutputPath { get; init; }
    /// <summary>0 = tek geçiş, 1 = analiz geçişi, 2 = ikinci geçiş.</summary>
    public int Pass { get; init; }
    public string? PassLogFile { get; init; }
    public CropRect? Crop { get; init; }
    public LoudnormMeasurement? Loudness { get; init; }
    public string? SidecarSubtitle { get; init; }
    /// <summary>
    /// Aynı biçimli dosyalar birleştirilirken (<see cref="MergeMode.Demuxer"/>) parçaları sayan liste dosyası.
    /// Önizlemede henüz yazılmamıştır; o zaman yerine anlaşılır bir ad gösterilir.
    /// </summary>
    public string? ConcatList { get; init; }
    /// <summary>
    /// Yalnızca kalite ölçümünün örnek kodlamalarında dolu (<see cref="QualitySearch.SampleRequest"/>): kareler sıfırdan
    /// başlayan, saniyede bu kadar karelik sabit bir ızgaraya oturtulur. Ölçümde kaynak da aynı ızgaraya oturtulduğundan
    /// her kare kendi karşılığıyla eşleşir; kapsayıcıların zaman damgasını farklı yuvarlaması eşleşmeyi kaydıramaz.
    /// </summary>
    public double? FrameGrid { get; init; }
}

/// <summary>
/// Ayarları ffmpeg argüman listesine çevirir. Asla string birleştirip kabuğa vermez:
/// liste doğrudan <see cref="System.Diagnostics.ProcessStartInfo.ArgumentList"/>'e gider,
/// böylece boşluklu ve Türkçe karakterli yollar tırnak sorunu yaşatmaz.
/// </summary>
public static class ArgumentBuilder
{
    public static string NullDevice => OperatingSystem.IsWindows() ? "NUL" : "/dev/null";

    public static List<string> Build(BuildRequest r)
    {
        var s = r.Settings;
        var m = r.Media;
        var enc = r.Encoder;
        var v = m.PrimaryVideo;
        var hasVideoOut = enc is not null && v is not null && s.Video.Codec != VideoCodec.None;
        var isCopy = enc?.Name == "copy";
        var firstPass = r.Pass == 1;
        var isGif = s.Container == Container.Gif;
        var speed = s.ChangesSpeed ? s.Speed : 1;
        // Farklı biçimli dosyalar birleştirilirken her parça ayrı giriştir ve hepsi tek bir filtre grafiğinde buluşur.
        var filterMerge = m.IsMerged && m.Merge == MergeMode.Filter;
        var a = new List<string>();

        // ---- Giriş ----
        // Donanım çözücü giriş başına ayarlanır; birleştirme grafiğinde girişler ayrı olduğu için kullanılmaz.
        var hardwareDecode = hasVideoOut && !isCopy && s.Video.HardwareDecode && !filterMerge;
        if (hardwareDecode && enc!.Backend == EncoderBackend.Nvenc)
            a.AddRange(["-hwaccel", "cuda"]);
        else if (hardwareDecode && enc!.IsHardware)
            a.AddRange(["-hwaccel", "auto"]);

        a.AddRange(ArgSplitter.Split(s.Custom.InputArgs));
        if (filterMerge)
        {
            foreach (var part in m.Parts) a.AddRange(["-i", part.Path]);
        }
        else
        {
            if (m.IsMerged) a.AddRange(["-f", "concat", "-safe", "0"]);
            if (s.TrimStart is > 0) a.AddRange(["-ss", F(s.TrimStart.Value)]);
            a.AddRange(["-i", m.IsMerged ? r.ConcatList ?? ConcatListPlaceholder : m.Path]);
        }

        // Yandaki altyazı yalnızca tek bir dosyaya aittir; birleştirilmiş işte zamanları tutmaz.
        var sidecar = !firstPass && !m.IsMerged && s.Subtitles.Mode == SubtitleMode.Keep && r.SidecarSubtitle is not null && SubtitleCodecFor(s.Container, "subrip") is not null
            ? r.SidecarSubtitle : null;
        if (sidecar is not null)
        {
            // Kırpma varsa altyazı dosyası da aynı saniyeden okunur; yoksa satırlar kayar.
            if (s.TrimStart is > 0) a.AddRange(["-ss", F(s.TrimStart.Value)]);
            a.AddRange(["-i", sidecar]);
        }

        if (s.TrimEnd is > 0)
            // -t çıktının süresidir: hız değişiyorsa kaynak süresi hıza bölünür.
            a.AddRange(["-t", F(Math.Max(0.1, (s.TrimEnd.Value - (s.TrimStart ?? 0)) / speed))]);

        List<AudioStreamInfo> audioTracks = firstPass ? [] : TrackSelector.Audio(s, m);

        // ---- Akış eşleme ----
        if (filterMerge)
        {
            var (graph, videoLabel, audioLabel) = MergeGraph(r, hasVideoOut, audioTracks);
            a.AddRange(["-filter_complex", graph]);
            if (videoLabel is not null) a.AddRange(["-map", $"[{videoLabel}]"]);
            if (audioLabel is not null) a.AddRange(["-map", $"[{audioLabel}]"]);
        }
        else
        {
            if (hasVideoOut) a.AddRange(["-map", $"0:{v!.Index}"]);
            foreach (var t in audioTracks) a.AddRange(["-map", $"0:{t.Index}"]);
        }

        List<SubtitleStreamInfo> subtitleMaps = firstPass || filterMerge ? [] : TrackSelector.Subtitles(s, m);
        foreach (var sub in subtitleMaps) a.AddRange(["-map", $"0:{sub.Index}"]);
        if (sidecar is not null) a.AddRange(["-map", "1:0"]);
        // MKV'ye gömülü yazı tipleri: ASS altyazılar bunlar olmadan yanlış görünür.
        if (!firstPass && !filterMerge && TrackSelector.KeepsAttachments(s, m))
            a.AddRange(["-map", "0:t"]);

        // ---- Video ----
        if (!hasVideoOut) a.Add("-vn");
        else if (isCopy)
        {
            a.AddRange(["-c:v", "copy"]);
            // Apple cihazlar HEVC'yi yalnızca hvc1 etiketiyle oynatır (MKV'den gelen akış hev1 olur)
            if (v!.Codec == "hevc" && s.Container is Container.Mp4 or Container.Mov) a.AddRange(["-tag:v", "hvc1"]);
        }
        else
        {
            // Birleştirme grafiğinde video filtreleri zaten -filter_complex'in içindedir.
            if (!filterMerge && VideoFilterGraph(r) is { } graph) a.AddRange(["-vf", graph]);
            a.AddRange(VideoCodecArgs(r));
        }

        // ---- Ses ----
        if (audioTracks.Count == 0) a.Add("-an");
        else
        {
            a.AddRange(AudioCodecArgs(s));
            var af = filterMerge ? [] : AudioFilters(r, audioTracks);
            if (af.Count > 0) a.AddRange(["-af", string.Join(",", af)]);
            if (s.Audio.Channels is int ch) a.AddRange(["-ac", ch.ToString(CultureInfo.InvariantCulture)]);
            // loudnorm içeride 192 kHz'e çıkarır; örnekleme hızını sabitlemek şart.
            int? rate = s.Audio.SampleRate;
            if (rate is null && s.Audio.Normalize)
                rate = audioTracks[0].SampleRate is >= 44100 and <= 48000 ? audioTracks[0].SampleRate : 48000;
            if (rate is int ar && s.Audio.Codec != AudioCodec.Copy) a.AddRange(["-ar", ar.ToString(CultureInfo.InvariantCulture)]);

            // Dile göre seçimde ilk yazılan dil açılışta çalan parça olmalı; kaynaktaki "varsayılan" işareti başka parçada kalabilir.
            if (s.Audio.Tracks == AudioTrackSelection.ByLanguage)
            {
                a.AddRange(["-disposition:a:0", "default"]);
                for (var i = 1; i < audioTracks.Count; i++) a.AddRange([$"-disposition:a:{i}", "0"]);
            }
        }

        // ---- Altyazı ----
        if (firstPass || s.Subtitles.Mode != SubtitleMode.Keep || (subtitleMaps.Count == 0 && sidecar is null)) a.Add("-sn");
        else a.AddRange(SubtitleCodecArgs(s.Container, subtitleMaps, sidecar is not null));

        // ---- Meta veri ----
        if (!firstPass && !isGif)
        {
            a.AddRange(["-map_metadata", s.Metadata.KeepMetadata ? "0" : "-1"]);
            // Hız değişince bölüm işaretleri yanlış saniyeye düşer.
            // Birleştirilen dosyada parçaların bölüm işaretleri ilk parçanın saniyelerinde kalır; taşınmaz.
            a.AddRange(["-map_chapters", s.Metadata.KeepChapters && speed == 1 && !m.IsMerged ? "0" : "-1"]);
            if (s.Metadata.FastStart && s.Container is Container.Mp4 or Container.Mov or Container.M4a)
                a.AddRange(["-movflags", "+faststart"]);
        }

        a.AddRange(ArgSplitter.Split(s.Custom.OutputArgs));

        if (firstPass) a.AddRange(["-f", "null", NullDevice]);
        else a.Add(r.OutputPath);
        return a;
    }

    /// <summary>Önizlemede, liste dosyası henüz yazılmamışken komutta görünen ad.</summary>
    public const string ConcatListPlaceholder = "birlestirme-listesi.txt";

    /// <summary>
    /// Farklı biçimli dosyalar için <c>-filter_complex</c>: parçalar ortak tuvale getirilip eklenir, ardından tek dosyada
    /// <c>-vf</c> ve <c>-af</c> ile uygulanan filtreler aynı sırayla birleşmiş görüntüye ve sese uygulanır.
    /// </summary>
    private static (string Graph, string? VideoLabel, string? AudioLabel) MergeGraph(BuildRequest r, bool withVideo, List<AudioStreamInfo> audioTracks)
    {
        var videoChain = withVideo ? VideoFilterGraph(r, "cv") : null;
        var audioChain = audioTracks.Count > 0 ? AudioFilters(r, audioTracks) : [];
        var withAudio = audioTracks.Count > 0;
        // Girişler ayrı ayrı açıldığı için "-ss" ile tek bir başlangıç noktası verilemez; baştaki kesim, birleşmiş
        // görüntüye ve sese filtreyle uygulanır. Zaman sıfırlanır ki hız ve karartma tek dosyadaki gibi hesaplansın.
        var cut = r.Settings.TrimStart is > 0 ? F(r.Settings.TrimStart.Value) : null;

        // Ardından filtre gelmiyorsa bir önceki adım doğrudan çıkış etiketine yazar.
        var videoNext = videoChain is null ? "vout" : "cv";
        var audioNext = audioChain.Count == 0 ? "aout" : "ca";
        var graph = MergePlan.ConcatGraph(r.Settings, r.Media,
            withVideo ? cut is null ? videoNext : "jv" : null,
            withAudio ? cut is null ? audioNext : "ja" : null);
        if (cut is not null && withVideo) graph += $";[jv]trim=start={cut},setpts=PTS-STARTPTS[{videoNext}]";
        if (cut is not null && withAudio) graph += $";[ja]atrim=start={cut},asetpts=PTS-STARTPTS[{audioNext}]";
        if (videoChain is not null) graph += $";{videoChain}[vout]";
        if (audioChain.Count > 0) graph += $";[ca]{string.Join(",", audioChain)}[aout]";
        return (graph, withVideo ? "vout" : null, withAudio ? "aout" : null);
    }

    // ------------------------------------------------------------------ video

    /// <summary>
    /// Asıl kodlamadaki video filtrelerinin aynısı, çıkış etiketi konmamış olarak. Kalite ölçümünde ve önizlemede
    /// kaynağı, kodlanmış örnekle aynı işlemlerden geçirmek için kullanılır. Uygulanacak filtre yoksa null.
    /// </summary>
    /// <param name="input">
    /// <c>-filter_complex</c> içinde zincirin bağlanacağı giriş (ör. <c>1:0</c>); <c>-vf</c> için null.
    /// </param>
    public static string? VideoFilterChain(BuildRequest r, string? input) => VideoFilterGraph(r, input);

    /// <summary>
    /// <c>-vf</c> değeri. Sıra önemlidir: önce kaynağı düzelten filtreler (geçmeli görüntü, kırpma, ölçek), sonra görüntüyü
    /// değiştirenler, en sonda zamanı değiştirenler (hız, karartma). Filigran varsa zincir etiketli bir grafiğe dönüşür;
    /// GIF'te sona palet üretimi eklenir.
    /// </summary>
    /// <param name="input">
    /// <c>-filter_complex</c> içinde kullanılırken zincirin okuyacağı etiket (köşeli parantezsiz). <c>-vf</c> için null:
    /// orada giriş kendiliğinden bağlanır ve adı <c>[in]</c>'dir.
    /// </param>
    private static string? VideoFilterGraph(BuildRequest r, string? input = null)
    {
        var s = r.Settings;
        var v = r.Media.PrimaryVideo!;
        var geo = PictureGeometry.Compute(s, v, r.Crop);
        var speed = s.ChangesSpeed ? s.Speed : 1;
        var f = new List<string>();      // filigrandan önce
        var after = new List<string>();  // filigrandan sonra

        if (r.FrameGrid is not null) f.Add("setpts=PTS-STARTPTS");

        switch (s.Picture.Deinterlace)
        {
            case DeinterlaceMode.Auto when v.IsInterlaced:
                f.Add("bwdif=mode=send_frame:deint=interlaced"); break;
            case DeinterlaceMode.Always:
                f.Add("bwdif=mode=send_frame"); break;
        }

        f.AddRange(geo.CropFilters);
        if (geo.ScaleFilter is not null) f.Add(geo.ScaleFilter);

        if (s.Picture.MaxFps is double maxFps && v.FrameRate > maxFps + 0.01)
            f.Add($"fps={RateText(maxFps)}");

        if (s.Color.ToneMapToSdr && v.IsHdr)
            f.Add($"zscale=t=linear:npl=100,format=gbrpf32le,zscale=p=bt709,tonemap=tonemap={s.Color.ToneMapAlgorithm}:desat=0,zscale=t=bt709:m=bt709:r=tv");

        switch (s.Picture.Denoise)
        {
            case DenoiseLevel.Light: f.Add("hqdn3d=1.5:1.5:6:6"); break;
            case DenoiseLevel.Medium: f.Add("hqdn3d=3:3:9:9"); break;
            case DenoiseLevel.Strong: f.Add("nlmeans=s=4"); break;
        }

        switch (s.Picture.Rotate)
        {
            case 90: f.Add("transpose=1"); break;
            case 180: f.Add("hflip,vflip"); break;
            case 270: f.Add("transpose=2"); break;
        }
        if (s.Picture.FlipHorizontal) f.Add("hflip");
        if (s.Picture.FlipVertical) f.Add("vflip");

        if (!string.IsNullOrWhiteSpace(s.Custom.ExtraVideoFilter)) f.Add(s.Custom.ExtraVideoFilter.Trim());

        if (s.Subtitles.Mode == SubtitleMode.BurnIn && r.Pass != 1)
        {
            string? burn = null;
            if (r.SidecarSubtitle is not null)
                burn = $"subtitles={FilterPath(r.SidecarSubtitle)}";
            else if (TrackSelector.BurnIn(s, r.Media) is { } embedded)
                burn = $"subtitles={FilterPath(r.Media.Path)}:si={embedded.FilterIndex.ToString(CultureInfo.InvariantCulture)}";
            if (burn is not null)
            {
                // -ss girişten önce olduğu için kareler 0'dan başlar; altyazı filtresi ise dosyadaki asıl zamana bakar.
                // Filtreden önce zaman damgası kırpma kadar ileri, sonra geri alınır.
                if (s.TrimStart is > 0)
                {
                    var shift = F(s.TrimStart.Value);
                    after.Add($"setpts=PTS+{shift}/TB");
                    after.Add(burn);
                    after.Add($"setpts=PTS-{shift}/TB");
                }
                else after.Add(burn);
            }
        }

        if (speed != 1)
        {
            after.Add($"setpts=PTS/{F(speed)}");
            // Kare hızı kaynaktaki gibi kalır: hızlandırınca fazla kareler atılır, yavaşlatınca aradakiler yinelenir.
            // Açıkça yazılmazsa sonuç ffmpeg sürümüne ve kapsayıcıya göre değişir.
            after.Add($"fps={RateText(OutputFps(s, v))}");
        }

        // Karartma en sondadır: süreler çıktının (kırpılmış, hızı değişmiş) zamanına göre verilir.
        var total = TargetSizeCalculator.EffectiveDuration(s, r.Media).TotalSeconds;
        if (s.FadeIn > 0) after.Add($"fade=t=in:st=0:d={F(s.FadeIn)}");
        if (s.FadeOut > 0 && r.Media.Duration > TimeSpan.Zero)
            after.Add($"fade=t=out:st={F(Math.Max(0, total - s.FadeOut))}:d={F(s.FadeOut)}");

        if (r.FrameGrid is { } grid && (after.Count == 0 || after[^1] != $"fps={RateText(grid)}"))
            after.Add($"fps={RateText(grid)}");

        string? graph;
        var wm = s.Picture.Watermark;
        if (wm.IsEnabled)
        {
            // Logo, videonun o andaki genişliğine göre boyutlanır. PNG saydamlığı için rgba'ya çevrilir;
            // format=auto olmadan overlay 10-bit videoyu 8-bit'e düşürür.
            var width = Math.Max(16, (int)Math.Round(geo.Width * Math.Clamp(wm.WidthPercent, 1, 100) / 100.0) & ~1);
            var margin = ((int)Math.Round(geo.Width * Math.Clamp(wm.MarginPercent, 0, 25) / 100.0)).ToString(CultureInfo.InvariantCulture);
            var (x, y) = wm.Position switch
            {
                WatermarkPosition.TopLeft => (margin, margin),
                WatermarkPosition.TopRight => ($"W-w-{margin}", margin),
                WatermarkPosition.BottomLeft => (margin, $"H-h-{margin}"),
                WatermarkPosition.Center => ("(W-w)/2", "(H-h)/2"),
                _ => ($"W-w-{margin}", $"H-h-{margin}")
            };
            var logo = $"movie={FilterPath(wm.Path)},scale={width.ToString(CultureInfo.InvariantCulture)}:-1,format=rgba";
            if (wm.Opacity < 99.5) logo += $",colorchannelmixer=aa={F(Math.Clamp(wm.Opacity, 0, 100) / 100)}";
            var overlay = $"overlay={x}:{y}:format=auto";

            var source = input is null ? "" : $"[{input}]";
            graph = f.Count > 0
                ? $"{source}{string.Join(",", f)}[base];{logo}[wm];[base][wm]{overlay}"
                : $"{logo}[wm];[{input ?? "in"}][wm]{overlay}";
            if (after.Count > 0) graph += "," + string.Join(",", after);
        }
        else
        {
            f.AddRange(after);
            graph = f.Count > 0 ? (input is null ? "" : $"[{input}]") + string.Join(",", f) : null;
        }

        if (s.Container == Container.Gif)
        {
            // GIF en çok 256 renk taşır. Paleti videonun kendisinden üretmek, sabit palete göre çok daha temiz sonuç verir.
            var (generate, apply) = s.Video.GifQuality switch
            {
                GifQuality.Best => ("palettegen=stats_mode=full", "paletteuse=dither=sierra2_4a"),
                GifQuality.Small => ("palettegen=max_colors=64:stats_mode=diff", "paletteuse=dither=bayer:bayer_scale=3:diff_mode=rectangle"),
                _ => ("palettegen=stats_mode=diff", "paletteuse=dither=bayer:bayer_scale=5:diff_mode=rectangle")
            };
            var palette = $"split[g1][g2];[g1]{generate}[pal];[g2][pal]{apply}";
            graph = graph is null ? (input is null ? "" : $"[{input}]") + palette : graph + "," + palette;
        }
        return graph;
    }

    /// <summary>Çıktının kare hızı: kaynağınki, "en fazla" sınırıyla kırpılmış.</summary>
    public static double OutputFps(EncodeSettings s, VideoStreamInfo v) =>
        Math.Min(v.FrameRate > 0 ? v.FrameRate : 30, s.Picture.MaxFps ?? double.MaxValue);

    /// <summary>
    /// Kare hızını <c>fps</c> filtresinin anlayacağı biçimde yazar. Yayın hızları (23,976 · 29,97 · 59,94) kesir olarak
    /// verilir: "29.97" yazmak 2997/100 demektir ve dosyayı standart dışı bir hıza çevirir.
    /// </summary>
    public static string RateText(double fps)
    {
        if (!(fps > 0) || double.IsInfinity(fps)) return "30";
        var whole = Math.Round(fps);
        if (Math.Abs(fps - whole) < 0.0005) return whole.ToString("0", CultureInfo.InvariantCulture);
        var broadcast = Math.Round(fps * 1.001);
        if (broadcast > 0 && Math.Abs(fps - broadcast * 1000 / 1001) < 0.0005)
            return broadcast.ToString("0", CultureInfo.InvariantCulture) + "000/1001";
        return fps.ToString("0.######", CultureInfo.InvariantCulture);
    }

    private static IEnumerable<string> VideoCodecArgs(BuildRequest r)
    {
        var s = r.Settings;
        var vs = s.Video;
        var enc = r.Encoder!;
        var v = r.Media.PrimaryVideo!;
        var a = new List<string> { "-c:v", enc.Name };
        var name = enc.Name;

        var bitrateKbps = vs.RateControl switch
        {
            RateControl.AverageBitrate => vs.BitrateKbps,
            RateControl.TargetSize => TargetSizeCalculator.VideoKbps(s, r.Media),
            _ => 0
        };
        var usesBitrate = bitrateKbps > 0;
        var q = vs.Quality.ToString(CultureInfo.InvariantCulture);

        switch (enc.Backend)
        {
            case EncoderBackend.Nvenc:
                a.AddRange(["-preset", vs.Speed switch { SpeedPreset.Fast => "p3", SpeedPreset.Slow => "p7", _ => "p5" }]);
                a.AddRange(["-tune", TuneFor(name, vs.Tune) ?? "hq"]);
                if (usesBitrate)
                    a.AddRange(["-rc", "vbr", "-b:v", K(bitrateKbps), "-maxrate", K(bitrateKbps * 3 / 2), "-bufsize", K(bitrateKbps * 2), "-multipass", "fullres"]);
                else
                    a.AddRange(["-rc", "vbr", "-cq", q, "-b:v", "0"]);
                if (vs.Lookahead is int la) a.AddRange(["-rc-lookahead", la.ToString(CultureInfo.InvariantCulture)]);
                if (vs.AdaptiveQuantization)
                {
                    a.AddRange(["-spatial-aq", "1"]);
                    if (name != "av1_nvenc") a.AddRange(["-temporal-aq", "1"]);
                }
                break;

            case EncoderBackend.Qsv:
                a.AddRange(["-preset", vs.Speed switch { SpeedPreset.Fast => "veryfast", SpeedPreset.Slow => "veryslow", _ => "medium" }]);
                if (usesBitrate) a.AddRange(["-b:v", K(bitrateKbps), "-maxrate", K(bitrateKbps * 3 / 2)]);
                else a.AddRange(["-global_quality", q]);
                if (vs.Lookahead is int qla) a.AddRange(["-look_ahead_depth", qla.ToString(CultureInfo.InvariantCulture)]);
                break;

            case EncoderBackend.Amf:
                a.AddRange(["-quality", vs.Speed switch { SpeedPreset.Fast => "speed", SpeedPreset.Slow => "quality", _ => "balanced" }]);
                if (usesBitrate) a.AddRange(["-rc", "vbr_peak", "-b:v", K(bitrateKbps), "-maxrate", K(bitrateKbps * 3 / 2)]);
                else
                {
                    a.AddRange(["-rc", "cqp", "-qp_i", q, "-qp_p", q]);
                    if (name != "av1_amf") a.AddRange(["-qp_b", q]);
                }
                break;

            default:
                switch (name)
                {
                    case "libx264":
                    case "libx265":
                        a.AddRange(["-preset", vs.Speed switch { SpeedPreset.Fast => "veryfast", SpeedPreset.Slow => "slow", _ => "medium" }]);
                        if (usesBitrate)
                        {
                            a.AddRange(["-b:v", K(bitrateKbps)]);
                            if (r.Pass == 0) a.AddRange(["-maxrate", K(bitrateKbps * 3 / 2), "-bufsize", K(bitrateKbps * 2)]);
                        }
                        else a.AddRange(["-crf", q]);
                        if (TuneFor(name, vs.Tune) is { } tune) a.AddRange(["-tune", tune]);
                        if (name == "libx264")
                        {
                            if (r.Pass > 0 && r.PassLogFile is not null)
                                a.AddRange(PassArgs(r.Pass, r.PassLogFile));
                            if (vs.Lookahead is int xla) a.AddRange(["-rc-lookahead", xla.ToString(CultureInfo.InvariantCulture)]);
                            if (!vs.AdaptiveQuantization) a.AddRange(["-aq-mode", "0"]);
                        }
                        else
                        {
                            // x265 kendi seçeneklerini tek bir -x265-params içinde, ':' ile ayrılmış ister
                            var x265 = new List<string>();
                            if (r.Pass > 0 && r.PassLogFile is not null) { x265.Add($"pass={r.Pass}"); x265.Add($"stats={X265Path(r.PassLogFile)}"); }
                            if (vs.Lookahead is int hla) x265.Add($"rc-lookahead={hla.ToString(CultureInfo.InvariantCulture)}");
                            if (!vs.AdaptiveQuantization) x265.Add("aq-mode=0");
                            if (x265.Count > 0) a.AddRange(["-x265-params", string.Join(':', x265)]);
                        }
                        break;

                    case "libsvtav1":
                        a.AddRange(["-preset", vs.Speed switch { SpeedPreset.Fast => "10", SpeedPreset.Slow => "4", _ => "7" }]);
                        if (usesBitrate) a.AddRange(["-b:v", K(bitrateKbps)]);
                        else a.AddRange(["-crf", q]);
                        break;

                    case "libaom-av1":
                        // Varsayılan hız (cpu-used 1) saatler sürer; row-mt olmadan da çekirdeklerin çoğu boş kalır.
                        a.AddRange(["-cpu-used", vs.Speed switch { SpeedPreset.Fast => "8", SpeedPreset.Slow => "4", _ => "6" }, "-row-mt", "1"]);
                        if (usesBitrate) a.AddRange(["-b:v", K(bitrateKbps)]);
                        else a.AddRange(["-crf", q, "-b:v", "0"]);
                        break;

                    case "libvpx-vp9":
                        a.AddRange(["-deadline", "good", "-cpu-used", vs.Speed switch { SpeedPreset.Fast => "4", SpeedPreset.Slow => "1", _ => "2" }, "-row-mt", "1"]);
                        if (usesBitrate) a.AddRange(["-b:v", K(bitrateKbps)]);
                        else a.AddRange(["-crf", q, "-b:v", "0"]);
                        if (r.Pass > 0 && r.PassLogFile is not null)
                            a.AddRange(PassArgs(r.Pass, r.PassLogFile));
                        break;

                    case "prores_ks":
                        a.AddRange(["-profile:v", ((int)vs.ProResProfile).ToString(CultureInfo.InvariantCulture), "-vendor", "apl0"]);
                        break;

                    case "ffv1":
                        a.AddRange(["-level", "3", "-g", "1", "-slices", "16", "-slicecrc", "1"]);
                        break;

                    case "dnxhd":
                        // DNxHR: çözünürlükten bağımsız profiller. Bit hızını profil belirler.
                        a.AddRange(["-profile:v", vs.DnxHrProfile switch
                        {
                            DnxHrProfile.Lb => "dnxhr_lb",
                            DnxHrProfile.Sq => "dnxhr_sq",
                            DnxHrProfile.Hqx => "dnxhr_hqx",
                            DnxHrProfile.FourFourFour => "dnxhr_444",
                            _ => "dnxhr_hq"
                        }]);
                        break;

                    case "gif":
                        a.AddRange(["-loop", vs.GifLoop ? "0" : "-1"]);
                        break;
                }
                break;
        }

        // Ortak ayarlar
        var intraOnly = name is "prores_ks" or "ffv1" or "dnxhd" or "gif";
        if (!intraOnly && vs.KeyframeSeconds is double ks && ks > 0)
        {
            var fps = OutputFps(s, v);
            a.AddRange(["-g", Math.Max(1, (int)Math.Round(ks * fps)).ToString(CultureInfo.InvariantCulture)]);
        }
        if (vs.BFrames is int bf && !intraOnly && name is not ("libvpx-vp9" or "libsvtav1" or "libaom-av1"))
            a.AddRange(["-bf", bf.ToString(CultureInfo.InvariantCulture)]);
        if (!string.IsNullOrWhiteSpace(vs.Profile) && enc.Codec is VideoCodec.H264 or VideoCodec.Hevc)
            a.AddRange(["-profile:v", ProfileFor(name, vs.Profile)]);

        if (PixelFormat(r) is string pf) a.AddRange(["-pix_fmt", pf]);
        a.AddRange(ColorArgs(r));

        // Apple cihazlar HEVC'yi yalnızca hvc1 etiketiyle oynatır
        if (enc.Codec == VideoCodec.Hevc && s.Container is Container.Mp4 or Container.Mov)
            a.AddRange(["-tag:v", "hvc1"]);
        return a;
    }

    private static string? PixelFormat(BuildRequest r)
    {
        var s = r.Settings;
        var enc = r.Encoder!;
        return enc.Name switch
        {
            "prores_ks" => s.Video.ProResProfile == ProResProfile.FourFourFourFour ? "yuva444p10le" : "yuv422p10le",
            "ffv1" or "gif" => null,
            "dnxhd" => s.Video.DnxHrProfile switch
            {
                DnxHrProfile.Hqx => "yuv422p10le",
                DnxHrProfile.FourFourFour => "yuv444p10le",
                _ => "yuv422p"
            },
            _ when s.Video.TenBit && !s.Color.ToneMapToSdr => enc.IsHardware ? "p010le" : "yuv420p10le",
            _ => enc.IsHardware && enc.Backend != EncoderBackend.Nvenc ? "nv12" : "yuv420p"
        };
    }

    private static IEnumerable<string> ColorArgs(BuildRequest r)
    {
        var v = r.Media.PrimaryVideo!;
        var s = r.Settings;
        if (r.Encoder?.Name == "gif") return [];
        if (s.Color.ToneMapToSdr && v.IsHdr)
            return ["-color_primaries", "bt709", "-color_trc", "bt709", "-colorspace", "bt709"];
        if (v.IsHdr && s.Color.KeepHdr && s.Video.TenBit)
            return ["-color_primaries", v.ColorPrimaries ?? "bt2020", "-color_trc", v.ColorTransfer ?? "smpte2084", "-colorspace", v.ColorSpace ?? "bt2020nc"];
        return [];
    }

    // ------------------------------------------------------------------ ses

    private static IEnumerable<string> AudioCodecArgs(EncodeSettings s)
    {
        var br = K(s.Audio.BitrateKbps);
        return s.Audio.Codec switch
        {
            AudioCodec.Copy => ["-c:a", "copy"],
            AudioCodec.Aac => ["-c:a", "aac", "-b:a", br],
            AudioCodec.Opus => ["-c:a", "libopus", "-b:a", br],
            AudioCodec.Mp3 => ["-c:a", "libmp3lame", "-b:a", br],
            AudioCodec.Flac => ["-c:a", "flac"],
            AudioCodec.Pcm => ["-c:a", "pcm_s16le"],
            // AC-3 en çok 640 kbps taşır
            AudioCodec.Ac3 => ["-c:a", "ac3", "-b:a", K(Math.Clamp(s.Audio.BitrateKbps, 64, 640))],
            AudioCodec.Eac3 => ["-c:a", "eac3", "-b:a", br],
            AudioCodec.Alac => ["-c:a", "alac"],
            AudioCodec.Vorbis => ["-c:a", "libvorbis", "-b:a", br],
            _ => []
        };
    }

    private static List<string> AudioFilters(BuildRequest r, List<AudioStreamInfo> tracks)
    {
        var s = r.Settings;
        var f = new List<string>();
        if (s.Audio.Codec == AudioCodec.Copy) return f;

        // libopus "5.1(side)" düzenini kabul etmez; standart düzene çevrilir.
        if (s.Audio.Codec == AudioCodec.Opus && s.Audio.Channels is null && tracks.Any(t => t.Channels > 2))
            f.Add("aformat=channel_layouts=7.1|5.1|stereo|mono");
        // AC-3 ve E-AC-3 kodlayıcıları en çok 5.1 kabul eder; 7.1 kaynak 5.1'e indirilir.
        if (s.Audio.Codec is AudioCodec.Ac3 or AudioCodec.Eac3 && s.Audio.Channels is null && tracks.Any(t => t.Channels > 6))
            f.Add("aformat=channel_layouts=5.1|stereo|mono");

        if (s.ChangesSpeed) f.AddRange(TempoFilters(s.Speed));

        // Seviye eşitleme zaten hedef yüksekliğe getirir; üstüne elle kazanç eklenmez.
        if (!s.Audio.Normalize && Math.Abs(s.Audio.GainDb) >= 0.05)
            f.Add($"volume={F(s.Audio.GainDb)}dB");

        if (s.Audio.Normalize)
        {
            var i = F(s.Audio.TargetLufs);
            var tp = F(s.Audio.TruePeak);
            f.Add(r.Loudness is { } l
                ? $"loudnorm=I={i}:TP={tp}:LRA=11:measured_I={F(l.InputI)}:measured_TP={F(l.InputTp)}:measured_LRA={F(l.InputLra)}:measured_thresh={F(l.InputThresh)}:offset={F(l.TargetOffset)}:linear=true"
                : $"loudnorm=I={i}:TP={tp}:LRA=11");
        }

        var total = TargetSizeCalculator.EffectiveDuration(s, r.Media).TotalSeconds;
        if (s.FadeIn > 0) f.Add($"afade=t=in:st=0:d={F(s.FadeIn)}");
        if (s.FadeOut > 0 && r.Media.Duration > TimeSpan.Zero)
            f.Add($"afade=t=out:st={F(Math.Max(0, total - s.FadeOut))}:d={F(s.FadeOut)}");
        return f;
    }

    /// <summary>
    /// atempo perdeyi bozmadan hızı değiştirir. Tek filtre 0,5–2 aralığında en iyi sonucu verir (2'nin üstünde
    /// örnek atlar); daha büyük ya da küçük çarpanlar bu aralıktaki adımlara bölünüp zincirlenir.
    /// </summary>
    public static List<string> TempoFilters(double speed)
    {
        var f = new List<string>();
        var remaining = speed;
        while (remaining > 2.0001) { f.Add("atempo=2"); remaining /= 2; }
        while (remaining < 0.4999) { f.Add("atempo=0.5"); remaining /= 0.5; }
        if (Math.Abs(remaining - 1) > 0.0001) f.Add($"atempo={F(remaining)}");
        return f;
    }

    // ------------------------------------------------------------------ altyazı

    /// <summary>Kaynak altyazı codec'i hedef kapsayıcıda hangi codec'le yazılır? null = bu kapsayıcı altyazı taşımaz.</summary>
    private static string? SubtitleCodecFor(Container c, string sourceCodec) => c switch
    {
        // MKV mov_text taşıyamaz; MP4 kaynaklı metin altyazılar SRT'ye çevrilir. Gerisi (ASS, PGS, SRT) aynen kopyalanır.
        Container.Mkv => sourceCodec == "mov_text" ? "srt" : "copy",
        Container.Mp4 or Container.Mov => "mov_text",
        Container.WebM => "webvtt",
        _ => null
    };

    /// <summary>
    /// Akış başına altyazı codec'i. Tek bir "-c:s" tüm akışlara uygulanır; MKV'de mov_text ile PGS yan yanaysa
    /// biri çevrilmeli, diğeri kopyalanmalıdır. Bu yüzden ortak codec verilir, farklı olanlar "-c:s:N" ile ezilir.
    /// </summary>
    private static List<string> SubtitleCodecArgs(Container c, List<SubtitleStreamInfo> mapped, bool hasSidecar)
    {
        var codecs = mapped.Select(x => SubtitleCodecFor(c, x.Codec)).ToList();
        if (hasSidecar) codecs.Add(SubtitleCodecFor(c, "subrip"));
        var common = codecs.GroupBy(x => x).OrderByDescending(g => g.Count()).First().Key;
        if (common is null) return [];

        var args = new List<string> { "-c:s", common };
        for (var i = 0; i < codecs.Count; i++)
            if (codecs[i] is { } codec && codec != common)
                args.AddRange([$"-c:s:{i}", codec]);
        return args;
    }

    /// <summary>
    /// "İnce ayar" değeri kodlayıcıya göre geçerli mi? x264, x265 ve NVENC'in tune adları birbirinden farklıdır;
    /// geçersiz ad ffmpeg'i başlamadan düşürür. Karşılığı yoksa null döner ve seçenek hiç yazılmaz.
    /// </summary>
    public static string? TuneFor(string encoder, string? tune)
    {
        if (string.IsNullOrWhiteSpace(tune)) return null;
        tune = tune.Trim().ToLowerInvariant();
        return encoder switch
        {
            "libx264" => tune switch
            {
                "film" or "animation" or "grain" or "stillimage" or "fastdecode" or "zerolatency" => tune,
                "ll" => "zerolatency",
                _ => null
            },
            "libx265" => tune switch
            {
                "grain" or "animation" or "fastdecode" or "zerolatency" => tune,
                "ll" => "zerolatency",
                _ => null
            },
            _ when encoder.EndsWith("_nvenc", StringComparison.Ordinal) => tune switch
            {
                "hq" or "ll" or "ull" or "lossless" => tune,
                "zerolatency" => "ll",
                _ => null
            },
            _ => null
        };
    }

    private static string ProfileFor(string encoder, string profile) =>
        // AMF "baseline" yerine "constrained_baseline" adını kullanır
        encoder == "h264_amf" && profile == "baseline" ? "constrained_baseline" : profile;

    // ------------------------------------------------------------------ yardımcılar

    /// <summary>
    /// Filtre grafiği içinde dosya yolu. İki ayrı kaçış katmanı vardır:
    /// 1) filtre seçeneği ayrıştırıcısı: <c>\</c>, <c>:</c> ve <c>'</c> ters eğik çizgiyle kaçırılır;
    /// 2) filtre grafiği ayrıştırıcısı: tümü tek tırnağa alınır (virgül, köşeli parantez, noktalı virgül korunur),
    ///    tırnağın içinde kaçış olmadığı için kesme işareti <c>'\''</c> biçiminde yazılır.
    /// Windows yolundaki ters eğik çizgiler önce / yapılır.
    /// </summary>
    public static string FilterPath(string path)
    {
        var option = path.Replace("\\", "/").Replace(":", "\\:").Replace("'", "\\'");
        return "'" + option.Replace("'", "'\\''") + "'";
    }

    /// <summary>
    /// İki geçişin bayrakları yalnızca görüntüye verilir. Düz "-pass 2" güncel FFmpeg'de ses kodlayıcısına da uygulanır;
    /// o da 1. geçişte (-an) hiç yazılmamış "…-1.log" dosyasını arar ve iş "I/O error" ile düşer.
    /// </summary>
    private static string[] PassArgs(int pass, string logFile) =>
        ["-pass:v", pass.ToString(CultureInfo.InvariantCulture), "-passlogfile:v", logFile];

    private static string X265Path(string path) => path.Replace("\\", "/").Replace(":", "\\:");

    private static string K(int kbps) => kbps.ToString(CultureInfo.InvariantCulture) + "k";
    private static string F(double d) => d.ToString("0.###", CultureInfo.InvariantCulture);
}
