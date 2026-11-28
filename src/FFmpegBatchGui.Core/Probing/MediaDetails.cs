using System.Globalization;
using FFmpegBatchGui.Core.Models;
using FFmpegBatchGui.Core.Transcoding;

namespace FFmpegBatchGui.Core.Probing;

/// <summary>"Medya ayrıntıları" tablosunun bir satırı: solda ne olduğu ("Ses 2"), sağda ayrıntısı.</summary>
public sealed record MediaDetailRow(string Label, string Value);

/// <summary>
/// ffprobe analizini okunur bir tabloya çevirir: dosya, video, her ses ve altyazı parçası ayrı satırda.
/// Kuyruktaki tek satırlık özet ("H.264 1080p") çoğu zaman yeter; "bu dosyada hangi dilde ses var, HDR mi,
/// altyazısı metin mi resim mi" sorularının cevabı buradadır.
/// </summary>
public static class MediaDetails
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");

    public static IReadOnlyList<MediaDetailRow> Describe(MediaInfo m)
    {
        var rows = new List<MediaDetailRow>();

        if (m.IsMerged)
        {
            rows.Add(new("Birleştirme", m.Merge == MergeMode.Filter
                ? $"{m.Parts.Count} dosya, biçimleri farklı ({m.MergeDifference}); yeniden kodlanarak eklenir"
                : $"{m.Parts.Count} dosya, aynı biçimde; yeniden kodlamadan eklenebilir"));
            for (var i = 0; i < m.Parts.Count; i++)
            {
                var p = m.Parts[i];
                rows.Add(new($"{i + 1}. dosya", Join(Path.GetFileName(p.Path), p.ShortDescription, Clock(p.Duration), Size(p.SizeBytes))));
            }
            rows.Add(new("Toplam", Join(Clock(m.Duration), Size(m.SizeBytes))));
            // Akış satırları ilk dosyanındır; farklı biçimli parçalarda diğerleri ona uydurulur.
        }
        else
        {
            rows.Add(new("Dosya", Join(Container(m), Clock(m.Duration), Size(m.SizeBytes), m.BitRate > 0 ? Kbps(m.BitRate) + " (toplam)" : null)));
        }

        var videos = m.Video.Where(v => !v.IsAttachedPicture).ToList();
        for (var i = 0; i < videos.Count; i++)
            rows.Add(new(videos.Count > 1 ? $"Video {i + 1}" : "Video", Video(videos[i])));

        for (var i = 0; i < m.Audio.Count; i++)
            rows.Add(new(m.Audio.Count > 1 ? $"Ses {i + 1}" : "Ses", Audio(m.Audio[i])));

        for (var i = 0; i < m.Subtitles.Count; i++)
            rows.Add(new(m.Subtitles.Count > 1 ? $"Altyazı {i + 1}" : "Altyazı", Subtitle(m.Subtitles[i])));

        if (m.CoverArt is { } cover)
            rows.Add(new("Kapak resmi", Join(CodecNames.Pretty(cover.Codec), $"{cover.Width}×{cover.Height}")));
        if (m.ChapterCount > 0) rows.Add(new("Bölümler", $"{m.ChapterCount} bölüm işareti"));
        if (m.AttachmentCount > 0) rows.Add(new("Ekler", $"{m.AttachmentCount} dosya (çoğunlukla altyazı yazı tipleri)"));
        return rows;
    }

    /// <summary>Panoya kopyalamak için düz metin: her satır "Etiket: değer".</summary>
    public static string ToText(IEnumerable<MediaDetailRow> rows) =>
        string.Join(Environment.NewLine, rows.Select(r => $"{r.Label}: {r.Value}"));

    private static string Video(VideoStreamInfo v)
    {
        var codec = CodecNames.Pretty(v.Codec) + (string.IsNullOrWhiteSpace(v.Profile) ? "" : $" ({v.Profile})");
        var fps = v.FrameRate > 0 ? v.FrameRate.ToString("0.###", Tr) + " fps" : null;
        var range = v.ColorTransfer switch
        {
            "smpte2084" => "HDR (PQ" + (v.ColorPrimaries == "bt2020" ? ", BT.2020)" : ")"),
            "arib-std-b67" => "HDR (HLG" + (v.ColorPrimaries == "bt2020" ? ", BT.2020)" : ")"),
            _ => "SDR"
        };
        // Telefon videosu: dosyada yatay saklanır, oynatıcı çevirir. Kullanıcı gördüğü boyutu bilmek ister.
        var rotated = Math.Abs(v.Rotation) % 360 != 0
            ? $"{Math.Abs(v.Rotation) % 360}° döndürülerek gösterilir ({v.DisplayWidth}×{v.DisplayHeight})"
            : null;
        return Join(codec, $"{v.Width}×{v.Height}", fps, $"{v.BitDepth}-bit", range,
            v.IsInterlaced ? "geçmeli (interlaced)" : null, rotated, string.IsNullOrWhiteSpace(v.PixelFormat) ? null : v.PixelFormat);
    }

    private static string Audio(AudioStreamInfo a)
    {
        var layout = a.Channels switch
        {
            1 => "mono",
            2 => "stereo",
            6 => "5.1",
            8 => "7.1",
            > 0 => $"{a.Channels} kanal",
            _ => null
        };
        var rate = a.SampleRate > 0 ? (a.SampleRate / 1000.0).ToString("0.#", Tr) + " kHz" : null;
        return Join(CodecNames.Pretty(a.Codec), layout, rate, a.BitRate > 0 ? Kbps(a.BitRate) : null,
            TrackSelector.DisplayName(a.Language), Title(a.Title), a.IsDefault ? "varsayılan" : null);
    }

    private static string Subtitle(SubtitleStreamInfo s)
    {
        var codec = s.Codec switch
        {
            "subrip" or "srt" => "SRT",
            "ass" or "ssa" => "ASS",
            "mov_text" => "MP4 metni",
            "webvtt" => "WebVTT",
            "hdmv_pgs_subtitle" => "PGS",
            "dvd_subtitle" => "DVD (VobSub)",
            "dvb_subtitle" => "DVB",
            _ => s.Codec.ToUpperInvariant()
        };
        // Resim tabanlı altyazı MP4'e yazılamaz ve videoya yakılamaz; ayrımı baştan göstermek sürprizi önler.
        return Join(codec, s.IsText ? "metin" : "resim", TrackSelector.DisplayName(s.Language), Title(s.Title),
            s.IsForced ? "zorunlu" : null, s.IsDefault ? "varsayılan" : null);
    }

    private static string Container(MediaInfo m)
    {
        var extension = Path.GetExtension(m.Path).TrimStart('.').ToUpperInvariant();
        return extension.Length > 0 ? extension : m.FormatName;
    }

    private static string? Title(string? title) => string.IsNullOrWhiteSpace(title) ? null : $"“{title.Trim()}”";

    private static string Kbps(long bitsPerSecond) => (bitsPerSecond / 1000.0).ToString("#,0", Tr) + " kbps";

    private static string? Clock(TimeSpan t) =>
        t <= TimeSpan.Zero ? null
        : t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}"
        : $"{t.Minutes}:{t.Seconds:00}";

    private static string? Size(long bytes)
    {
        if (bytes <= 0) return null;
        var mb = bytes / 1048576.0;
        if (mb >= 1024) return (mb / 1024).ToString("0.00", Tr) + " GB";
        return mb >= 10 ? mb.ToString("0", Tr) + " MB" : mb.ToString("0.0", Tr) + " MB";
    }

    private static string Join(params string?[] parts) => string.Join(" · ", parts.Where(p => !string.IsNullOrWhiteSpace(p)));
}
