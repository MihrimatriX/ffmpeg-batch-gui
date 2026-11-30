using System.Globalization;
using FFmpegBatchGui.Core.Models;

namespace FFmpegBatchGui.Core.Transcoding;

/// <summary>
/// Kırpma, ölçekleme ve döndürmeden sonra görüntünün kaç piksel olacağını hesaplar ve ilgili filtreleri üretir.
/// Boyut tek yerde hesaplanır; çünkü filigranın genişliği, hedef boyut için bit hızı sınırı ve boyut tahmini
/// hepsi "çıktı kaç piksel?" sorusuna aynı cevabı vermelidir.
/// </summary>
public sealed record PictureGeometry
{
    /// <summary>Sırasıyla uygulanacak <c>crop=</c> filtreleri (otomatik, elle, en-boy oranı).</summary>
    public IReadOnlyList<string> CropFilters { get; init; } = [];
    public string? ScaleFilter { get; init; }
    /// <summary>Çıktının genişliği ve yüksekliği (kırpma, ölçekleme ve döndürme sonrası).</summary>
    public int Width { get; init; }
    public int Height { get; init; }
    /// <summary>Elle kırpma görüntüde bir şey bırakmadığı için yok sayıldı mı?</summary>
    public bool ManualCropRejected { get; init; }

    public const int MinimumSide = 16;

    public static PictureGeometry Compute(EncodeSettings s, VideoStreamInfo v, CropRect? autoCrop = null)
    {
        var p = s.Picture;
        // ffmpeg telefon videolarını filtrelerden önce kendisi çevirir; hesap bu yüzden görünen boyutla başlar.
        var w = v.DisplayWidth;
        var h = v.DisplayHeight;
        var crops = new List<string>();
        var rejected = false;

        if (autoCrop is not null)
        {
            crops.Add(autoCrop.Filter);
            (w, h) = (autoCrop.Width, autoCrop.Height);
        }

        int left = Math.Max(0, p.CropLeft), right = Math.Max(0, p.CropRight), top = Math.Max(0, p.CropTop), bottom = Math.Max(0, p.CropBottom);
        if (left + right + top + bottom > 0 && w > 0 && h > 0)
        {
            // Kodlayıcılar çift boyut ister
            var cw = (w - left - right) & ~1;
            var ch = (h - top - bottom) & ~1;
            if (cw >= MinimumSide && ch >= MinimumSide)
            {
                crops.Add(Crop(cw, ch, left, top));
                (w, h) = (cw, ch);
            }
            else rejected = true;
        }

        if (ParseAspect(p.CropAspect) is { } aspect && w > 0 && h > 0)
        {
            var target = aspect.Width / (double)aspect.Height;
            var current = w / (double)h;
            if (current > target * 1.005)
            {
                var cw = Math.Max(MinimumSide, (int)Math.Round(h * target) & ~1);
                crops.Add(Crop(cw, h & ~1, (w - cw) / 2, 0));
                (w, h) = (cw, h & ~1);
            }
            else if (current < target / 1.005)
            {
                var ch = Math.Max(MinimumSide, (int)Math.Round(w / target) & ~1);
                crops.Add(Crop(w & ~1, ch, 0, (h - ch) / 2));
                (w, h) = (w & ~1, ch);
            }
        }

        string? scale = null;
        if (p.MaxHeight is int maxH && h > maxH)
        {
            scale = $"scale=-2:{maxH.ToString(CultureInfo.InvariantCulture)}:flags={p.Scaler}";
            w = Math.Max(2, (int)Math.Round(w * (double)maxH / h) & ~1);
            h = maxH;
        }

        if (p.Rotate is 90 or 270) (w, h) = (h, w);

        return new PictureGeometry { CropFilters = crops, ScaleFilter = scale, Width = w, Height = h, ManualCropRejected = rejected };
    }

    /// <summary>"16:9", "9/16", "1x1" → (16, 9). Geçersiz ya da boşsa null.</summary>
    public static (int Width, int Height)? ParseAspect(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var parts = text.Split([':', '/', 'x', 'X'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 2
            && int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var a)
            && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var b)
            && a is > 0 and <= 100 && b is > 0 and <= 100)
            return (a, b);
        return null;
    }

    private static string Crop(int w, int h, int x, int y) =>
        string.Create(CultureInfo.InvariantCulture, $"crop={w}:{h}:{x}:{y}");
}
