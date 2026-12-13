using FFmpegBatchGui.Core.Models;
using FFmpegBatchGui.Core.Transcoding;

namespace FFmpegBatchGui.Core.Queue;

/// <summary>
/// Arşiv küçültmenin kararları: hangi dosya yeniden kodlanmaya değmez, hangi çıktı tutulmaya değmez.
/// <para>
/// Yeniden kodlamak her seferinde biraz kalite götürür. Bir arşivi küçültürken amaç bu kaybı yalnızca karşılığında
/// yer kazanılan dosyalarda ödemektir: zaten verimli kodlanmış kaynak baştan atlanır, yeterince küçülmeyen çıktı
/// silinir ve orijinal yerinde bırakılır. Kararlar saftır (dosya sistemine dokunmaz), kuyruk motoru uygular.
/// </para>
/// </summary>
public static class ArchivePolicy
{
    /// <summary>
    /// Ölçüme dayalı tahmin, kodlamadan önce "değmez" demek için gereken payı bu kadar aşmalıdır. Örnekler videonun
    /// tamamını temsil etmeyebilir; sınırdaki dosya kodlanır ve gerçek boyutuna göre karar verilir.
    /// </summary>
    public const double PredictionMargin = 1.2;

    /// <summary>Codec'in sıkıştırma kuşağı: 1 = H.264, 2 = HEVC / VP9, 3 = AV1, 4 = VVC. Kayıpsız ve kurgu codec'leri 0'dır.</summary>
    public static int Generation(VideoCodec codec) => codec switch
    {
        VideoCodec.H264 => 1,
        VideoCodec.Hevc or VideoCodec.Vp9 => 2,
        VideoCodec.Av1 => 3,
        _ => 0
    };

    /// <summary>ffprobe'un verdiği codec adından kuşak; tanınmayan (eski ya da kurgu) codec 0'dır ve her zaman kodlanır.</summary>
    public static int Generation(string? ffprobeCodec) => ffprobeCodec?.ToLowerInvariant() switch
    {
        "h264" or "avc" => 1,
        "hevc" or "h265" or "vp9" => 2,
        "av1" => 3,
        "vvc" or "h266" => 4,
        _ => 0
    };

    /// <summary>
    /// Kaynak, hedef codec'le ya da daha verimlisiyle kodlanmışsa atlama nedeni; kodlanacaksa null.
    /// Kullanıcı görüntüyü değiştiriyorsa (küçültme, kesme, hız, filigran…) amaç sıkıştırma değildir ve dosya atlanmaz.
    /// </summary>
    public static string? SkipReason(EncodeSettings s, MediaInfo media, BatchOptions o)
    {
        if (!o.SkipEfficientSources || media.IsMerged || media.PrimaryVideo is not { } v) return null;
        var target = Generation(s.Video.Codec);
        var source = Generation(v.Codec);
        if (target == 0 || source < target || ChangesContent(s, v)) return null;
        return Loc.T("Kaynak zaten {0} ile kodlanmış; yeniden kodlamak yer kazandırmaz, yalnızca kalite kaybettirir.", CodecLabel(v.Codec));
    }

    /// <summary>Ayarlar görüntünün kendisini değiştiriyor mu (boyut, süre, hız, üstüne eklenenler)?</summary>
    public static bool ChangesContent(EncodeSettings s, VideoStreamInfo v)
    {
        if (s.TrimStart is > 0 || s.TrimEnd is > 0 || s.ChangesSpeed || s.FadeIn > 0 || s.FadeOut > 0) return true;
        var p = s.Picture;
        if (p.AutoCrop || p.Denoise != DenoiseLevel.Off || p.Rotate != 0 || p.FlipHorizontal || p.FlipVertical || p.Watermark.IsEnabled) return true;
        if (p.MaxFps is double fps && v.FrameRate > fps + 0.01) return true;
        if (s.Subtitles.Mode == SubtitleMode.BurnIn || s.Color.ToneMapToSdr) return true;
        var geometry = PictureGeometry.Compute(s, v);
        return geometry.Width != v.DisplayWidth || geometry.Height != v.DisplayHeight;
    }

    /// <summary>
    /// Çıktının boyutu kaynakla karşılaştırılabilir mi? Kesilen, hızı değişen ya da birleştirilen işte çıktı zaten
    /// başka bir süredir; yalnızca ses çıkarılan işte de küçülme sıkıştırmanın başarısı değildir.
    /// </summary>
    public static bool IsComparable(EncodeSettings s, MediaInfo media)
    {
        if (media.IsMerged || media.SizeBytes <= 0) return false;
        if (s.TrimStart is > 0 || s.TrimEnd is > 0 || s.ChangesSpeed) return false;
        return media.HasVideo == (s.Video.Codec != VideoCodec.None);
    }

    /// <summary>Çıktı, kaynaktan en az istenen yüzde kadar küçük mü?</summary>
    public static bool IsWorthKeeping(long sourceBytes, long outputBytes, int minSavingPercent) =>
        outputBytes <= sourceBytes * (1 - Math.Clamp(minSavingPercent, 0, 95) / 100.0);

    /// <summary>
    /// Ölçülen örneklere göre tahmin edilen çıktı, istenen kazancı açık farkla kaçırıyor mu? Doğruysa saatler sürecek
    /// kodlamaya hiç başlanmaz.
    /// </summary>
    public static bool IsHopeless(long sourceBytes, long predictedBytes, int minSavingPercent) =>
        predictedBytes > sourceBytes * (1 - Math.Clamp(minSavingPercent, 0, 95) / 100.0) * PredictionMargin;

    /// <summary>Kazanç yüzdesi; çıktı büyükse eksi değer.</summary>
    public static double SavingPercent(long sourceBytes, long outputBytes) =>
        sourceBytes <= 0 ? 0 : (1 - outputBytes / (double)sourceBytes) * 100;

    public static string CodecLabel(string ffprobeCodec) => ffprobeCodec.ToLowerInvariant() switch
    {
        "h264" or "avc" => "H.264",
        "hevc" or "h265" => "HEVC",
        "vvc" or "h266" => "VVC",
        "av1" => "AV1",
        "vp9" => "VP9",
        var other => other.ToUpperInvariant()
    };
}
