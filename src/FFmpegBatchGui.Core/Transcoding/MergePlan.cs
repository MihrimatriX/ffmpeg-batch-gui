using System.Globalization;
using System.Text;
using FFmpegBatchGui.Core.Models;

namespace FFmpegBatchGui.Core.Transcoding;

/// <summary>
/// Birden çok dosyayı tek çıktıda uç uca ekleme planı. FFmpeg'in iki ayrı yolu vardır ve hangisinin
/// kullanılacağına parçaların biçimi karar verir:
/// <list type="bullet">
/// <item><see cref="MergeMode.Demuxer"/>: parçalar aynı biçimdeyse (aynı kameranın bölümleri, bölünmüş kayıtlar)
/// liste dosyası tek bir giriş gibi okunur. Yeniden kodlamadan (kopyalayarak) birleştirme yalnızca böyle mümkündür;
/// bütün ses parçaları ve altyazılar da korunur.</item>
/// <item><see cref="MergeMode.Filter"/>: boyut, kare hızı ya da codec farklıysa her parça önce ilk dosyanın boyutuna
/// ve kare hızına getirilir, sonra <c>concat</c> filtresiyle eklenir. Yeniden kodlama şarttır.</item>
/// </list>
/// </summary>
public static class MergePlan
{
    /// <summary>
    /// Parçaların analizlerinden, kuyruğun tek dosya gibi kullanacağı birleşik analizi üretir: süre ve boyut toplanır,
    /// akışlar ilk parçadan alınır. Parçalar birleştirilemiyorsa nedenini söyleyen bir istisna fırlatır.
    /// </summary>
    public static MediaInfo Combine(IReadOnlyList<MediaInfo> parts)
    {
        if (parts.Count < 2) throw new InvalidOperationException(Loc.T("Birleştirmek için en az iki dosya gerekir."));
        if (parts.Any(p => p.IsMerged)) throw new InvalidOperationException(Loc.T("Zaten birleştirilmiş bir iş yeniden birleştirilemez; önce ayırın."));

        var withVideo = parts.Count(p => p.HasVideo);
        if (withVideo != 0 && withVideo != parts.Count)
        {
            var odd = parts.First(p => !p.HasVideo);
            throw new InvalidOperationException(Loc.T("Video dosyalarıyla yalnızca ses içeren dosyalar birleştirilemez: {0}", Path.GetFileName(odd.Path)));
        }
        if (withVideo == 0 && parts.Any(p => !p.HasAudio))
        {
            var odd = parts.First(p => !p.HasAudio);
            throw new InvalidOperationException(Loc.T("Bu dosyada ne video ne ses var: {0}", Path.GetFileName(odd.Path)));
        }

        var first = parts[0];
        var seconds = parts.Sum(p => p.Duration.TotalSeconds);
        var bytes = parts.Sum(p => p.SizeBytes);
        var reason = WhyDifferent(parts);

        var common = new MediaInfo
        {
            Path = first.Path,
            Duration = TimeSpan.FromSeconds(seconds),
            SizeBytes = bytes,
            FormatName = first.FormatName,
            BitRate = seconds > 0 ? (long)(bytes * 8 / seconds) : first.BitRate,
            Parts = parts.ToList(),
            MergeDifference = reason
        };

        if (reason is null)
        {
            // Liste dosyası ilk parçanın akış düzenini sunar; sıra numaraları aynen geçerlidir.
            var sameSubtitles = parts.All(p => p.Subtitles.Select(x => x.Codec).SequenceEqual(first.Subtitles.Select(x => x.Codec)));
            return common with
            {
                Merge = MergeMode.Demuxer,
                Video = first.Video,
                Audio = first.Audio,
                Subtitles = sameSubtitles ? first.Subtitles : []
            };
        }

        // Filtre yolunda her giriş ayrı açılır ve döndürme önceden uygulanır; ortak tuval ilk parçanın görünen boyutudur.
        // Çıktıda tek video ve tek ses parçası olur.
        var canvas = first.PrimaryVideo;
        var audio = parts.Select(p => p.Audio.FirstOrDefault()).FirstOrDefault(a => a is not null);
        return common with
        {
            Merge = MergeMode.Filter,
            Video = canvas is null ? [] : [canvas with
            {
                Width = canvas.DisplayWidth & ~1,
                Height = canvas.DisplayHeight & ~1,
                Rotation = 0,
                FrameRate = canvas.FrameRate > 0 ? canvas.FrameRate : 30,
                FrameCount = 0
            }],
            Audio = audio is null ? [] : [audio with { Language = null, Title = null, IsDefault = true }],
            Subtitles = []
        };
    }

    /// <summary>
    /// Parçalar yeniden kodlamadan uç uca eklenebilecek kadar aynı mı? Aynıysa null, değilse kullanıcıya gösterilecek
    /// kısa neden ("çözünürlük farklı: 1920×1080 ve 1280×720").
    /// </summary>
    public static string? WhyDifferent(IReadOnlyList<MediaInfo> parts)
    {
        var first = parts[0];
        var v0 = first.PrimaryVideo;
        foreach (var p in parts.Skip(1))
        {
            var v = p.PrimaryVideo;
            if (v0 is not null && v is not null)
            {
                if (v.Codec != v0.Codec) return Loc.T("video codec'i farklı: {0} ve {1}", CodecNames.Pretty(v0.Codec), CodecNames.Pretty(v.Codec));
                if (v.Width != v0.Width || v.Height != v0.Height || v.Rotation != v0.Rotation)
                    return Loc.T("çözünürlük farklı: {0}×{1} ve {2}×{3}", v0.DisplayWidth, v0.DisplayHeight, v.DisplayWidth, v.DisplayHeight);
                if (Math.Abs(v.FrameRate - v0.FrameRate) > 0.02)
                    return Loc.T("kare hızı farklı: {0} ve {1}", Fps(v0.FrameRate), Fps(v.FrameRate));
                if (v.PixelFormat != v0.PixelFormat) return Loc.T("renk biçimi farklı: {0} ve {1}", v0.PixelFormat, v.PixelFormat);
            }
            // Liste dosyası akışları sıra numarasıyla eşler: sıra farklıysa ses, görüntünün yerine geçer.
            if (p.Video.Count != first.Video.Count || v?.Index != v0?.Index) return Loc.T("akış düzeni farklı");

            if (p.Audio.Count != first.Audio.Count)
                return p.Audio.Count == 0 || first.Audio.Count == 0 ? Loc.T("bazı dosyalarda ses yok") : Loc.T("ses parçası sayısı farklı");
            for (var i = 0; i < p.Audio.Count; i++)
            {
                var (a0, a) = (first.Audio[i], p.Audio[i]);
                if (a.Codec != a0.Codec) return Loc.T("ses codec'i farklı: {0} ve {1}", CodecNames.Pretty(a0.Codec), CodecNames.Pretty(a.Codec));
                if (a.SampleRate != a0.SampleRate || a.Channels != a0.Channels) return Loc.T("ses biçimi farklı (örnekleme hızı ya da kanal sayısı)");
                if (a.Index != a0.Index) return Loc.T("akış düzeni farklı");
            }
            // Aynı codec farklı dosya türlerinde farklı paketlenir (MP4'te uzunluk önekli, TS'te başlangıç kodlu);
            // kopyalanarak eklenince ikinci parça bozuk oynar.
            if (p.FormatName != first.FormatName)
                return Loc.T("dosya türü farklı: {0} ve {1}", Path.GetExtension(first.Path).TrimStart('.').ToUpperInvariant(), Path.GetExtension(p.Path).TrimStart('.').ToUpperInvariant());
        }
        return null;
    }

    private static string Fps(double fps) => fps.ToString("0.##", Loc.Culture);

    /// <summary>
    /// concat ayrıştırıcısının okuduğu liste. Yol tek tırnak içine alınır; tırnağın içinde kaçış olmadığı için
    /// kesme işareti <c>'\''</c> biçiminde yazılır. Ters eğik çizgi de kaçış sayıldığından Windows yolları / ile yazılır.
    /// </summary>
    public static string ListFile(IEnumerable<string> paths)
    {
        var sb = new StringBuilder("ffconcat version 1.0\n");
        foreach (var path in paths)
            sb.Append("file '").Append(path.Replace('\\', '/').Replace("'", "'\\''")).Append("'\n");
        return sb.ToString();
    }

    /// <summary>
    /// Filtre yolunun <c>-filter_complex</c> başlangıcı: her parçayı ortak tuvale (boyut, kare hızı, ses biçimi) getirir
    /// ve uç uca ekler. Sessiz parçaya kendi süresi kadar sessizlik üretilir; yoksa ses, sonraki parçanın üstüne kayar.
    /// </summary>
    /// <param name="videoOut">Video çıkışının etiketi; null ise video eklenmez (yalnızca ses çıkarılıyorsa).</param>
    /// <param name="audioOut">Ses çıkışının etiketi; null ise ses eklenmez (ilk geçiş, "ses yok").</param>
    public static string ConcatGraph(EncodeSettings s, MediaInfo merged, string? videoOut, string? audioOut)
    {
        var canvas = merged.PrimaryVideo;
        var withVideo = videoOut is not null && canvas is not null;
        var template = merged.Audio.FirstOrDefault();
        var withAudio = audioOut is not null && template is not null;
        var rate = (s.Audio.SampleRate ?? (template?.SampleRate is >= 8000 and <= 192000 ? template.SampleRate : 48000)).ToString(CultureInfo.InvariantCulture);
        var layout = Layout(s.Audio.Channels ?? template?.Channels ?? 2);
        var chains = new List<string>();
        var joined = new StringBuilder();

        for (var i = 0; i < merged.Parts.Count; i++)
        {
            var part = merged.Parts[i];
            var n = i.ToString(CultureInfo.InvariantCulture);
            if (withVideo)
            {
                var w = canvas!.Width.ToString(CultureInfo.InvariantCulture);
                var h = canvas.Height.ToString(CultureInfo.InvariantCulture);
                // Oran korunur; boşta kalan yer siyah bantla doldurulur (yatay videoların arasına giren dikey klip gibi).
                chains.Add($"[{n}:{part.PrimaryVideo!.Index}]scale={w}:{h}:force_original_aspect_ratio=decrease:force_divisible_by=2,"
                           + $"pad={w}:{h}:(ow-iw)/2:(oh-ih)/2,setsar=1,fps={canvas.FrameRate.ToString("0.###", CultureInfo.InvariantCulture)}[v{n}]");
                joined.Append($"[v{n}]");
            }
            if (withAudio)
            {
                chains.Add(TrackSelector.PrimaryAudio(s, part) is { } track
                    ? $"[{n}:{track.Index}]aformat=sample_rates={rate}:channel_layouts={layout}[a{n}]"
                    : $"anullsrc=channel_layout={layout}:sample_rate={rate},atrim=duration={part.Duration.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture)}[a{n}]");
                joined.Append($"[a{n}]");
            }
        }

        joined.Append(CultureInfo.InvariantCulture, $"concat=n={merged.Parts.Count}:v={(withVideo ? 1 : 0)}:a={(withAudio ? 1 : 0)}");
        if (withVideo) joined.Append($"[{videoOut}]");
        if (withAudio) joined.Append($"[{audioOut}]");
        chains.Add(joined.ToString());
        return string.Join(";", chains);
    }

    private static string Layout(int channels) => channels switch
    {
        1 => "mono",
        6 => "5.1",
        8 => "7.1",
        _ => "stereo"
    };
}
