using System.IO;
using Avalonia.Data.Converters;
using Avalonia.Media.Imaging;

namespace FFmpegBatchGui.App.Infrastructure;

public static class Format
{
    public static string Bytes(long bytes)
    {
        if (bytes <= 0) return "—";
        double mb = bytes / 1048576.0;
        if (mb >= 1024) return (mb / 1024).ToString("0.0", Loc.Culture) + " GB";
        // 1 MB'ın altı "0.0 MB" diye görünmesin
        if (mb < 1) return Math.Max(1, bytes / 1024.0).ToString("0", Loc.Culture) + " KB";
        if (mb < 10) return mb.ToString("0.0", Loc.Culture) + " MB";
        return mb.ToString("0", Loc.Culture) + " MB";
    }

    public static string Duration(TimeSpan t)
    {
        if (t <= TimeSpan.Zero) return "—";
        if (t.TotalHours >= 1) return Loc.T("{0} sa {1} dk", (int)t.TotalHours, t.Minutes);
        if (t.TotalMinutes >= 1) return Loc.T("{0} dk {1} sn", t.Minutes, t.Seconds);
        return Loc.T("{0} sn", Math.Max(1, (int)Math.Round(t.TotalSeconds)));
    }

    public static string Number(double value, string format = "0.#") => value.ToString(format, Loc.Culture);
}

/// <summary>XAML'deki küçük dönüştürücüler: <c>{x:Static l:Convert.Is}</c> gibi kullanılır.</summary>
public static class Convert
{
    /// <summary>Değer parametreye eşit mi (metin olarak). Durum sınıfları için: <c>Classes.run="{Binding StatusKind, Converter=…, ConverterParameter=run}"</c>.</summary>
    public static IValueConverter Is { get; } = new FuncValueConverter<object?, object?, bool>((value, parameter) => value?.ToString() == parameter?.ToString());

    /// <summary>Küçük resmin dosya yolu → resim. Yol yoksa ya da okunamıyorsa boş (yedek simge görünür).</summary>
    public static IValueConverter Thumbnail { get; } = new FuncValueConverter<string?, Bitmap?>(LoadThumbnail);

    // ponytail: önbellek kuyruk boyunca büyür (satır başına ~20 KB); binlerce satırda LRU gerekirse eklenir.
    private static readonly Dictionary<string, Bitmap> Thumbnails = new(StringComparer.OrdinalIgnoreCase);

    private static Bitmap? LoadThumbnail(string? path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        if (Thumbnails.TryGetValue(path, out var cached)) return cached;
        try
        {
            // Belleğe alınır: dosya kilitlenmez, önbellek temizlenince silinebilir.
            using var stream = new MemoryStream(File.ReadAllBytes(path));
            return Thumbnails[path] = Bitmap.DecodeToWidth(stream, 160);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }
}
