using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using FFmpegBatchGui.Core.Models;

namespace FFmpegBatchGui.Core.Output;

public sealed record OutputRequest
{
    public required string SourcePath { get; init; }
    /// <summary>Dosya bir klasörle eklendiyse o klasör (yapıyı koru modunda göreli yol buna göre hesaplanır).</summary>
    public string? SourceRoot { get; init; }
    public required Preset Preset { get; init; }
    public required EncodeSettings Settings { get; init; }
    public MediaInfo? Media { get; init; }
    /// <summary>
    /// Birleştirilen işin öteki parçaları. Çıktı adı ilk dosyadan türetilir (<c>{ad}_birlesik</c>) ve
    /// hiçbir parçanın üzerine yazılmaz.
    /// </summary>
    public IReadOnlyList<string> OtherParts { get; init; } = [];
    /// <summary>Aynı kuyruktaki öteki işlerin kaynakları; "üzerine yaz" seçili olsa da üzerlerine yazılmaz.</summary>
    public IReadOnlyCollection<string> OtherSources { get; init; } = [];
    public int Counter { get; init; } = 1;
    public DateTime Now { get; init; } = DateTime.Now;
}

/// <summary>
/// Çıktı yolunu üretir: hedef klasör modu, ad şablonu, Türkçe karakter çevirisi, geçersiz karakter
/// temizliği ve ad çakışması. Dosya sistemine yalnızca <paramref name="exists"/> üzerinden bakar (test edilebilir).
/// </summary>
public static partial class OutputPathResolver
{
    public static string? Resolve(OutputRequest r, BatchOptions o, Func<string, bool>? exists = null, ISet<string>? reserved = null)
    {
        exists ??= File.Exists;
        var ext = EncodeSettings.ExtensionFor(r.Settings.Container);
        string dir, name;
        if (o.Destination == DestinationMode.ReplaceSource)
        {
            // Orijinalin yerine: kaynağın klasörü ve adı olduğu gibi kullanılır (şablon, alt klasör ve karakter
            // çevirisi uygulanmaz; dosya arşivde aynı adla bulunmalıdır). Uzantı çıktının türüne göre değişebilir.
            dir = Path.GetDirectoryName(r.SourcePath) ?? "";
            name = Path.GetFileNameWithoutExtension(r.SourcePath) + (r.OtherParts.Count > 0 ? MergedSuffix : "");
            // Uzantı da aynıysa çıktı kaynağın ta kendisidir: kuyruk önce orijinali kenara çeker, sonra çıktıyı adlandırır.
            var inPlace = Path.Combine(dir, name + ext);
            if (r.OtherParts.Count == 0 && PathEquals(inPlace, r.SourcePath))
            {
                reserved?.Add(inPlace);
                return inPlace;
            }
        }
        else
        {
            dir = ResolveDirectory(r, o);
            name = RenderName(o.NameTemplate, r, o);
            if (string.IsNullOrWhiteSpace(name)) name = Path.GetFileNameWithoutExtension(r.SourcePath);
        }

        var candidate = Path.Combine(dir, name + ext);

        // Kaynağın (birleştirmede hiçbir parçanın) üzerine yazmak asla seçenek değildir
        bool IsSource(string p) => PathEquals(p, r.SourcePath) || r.OtherParts.Any(part => PathEquals(p, part));
        for (var i = 1; IsSource(candidate) && i < 10_000; i++)
            candidate = Path.Combine(dir, $"{name}_{i}{ext}");

        bool Reserved(string p) => (reserved?.Contains(p) ?? false) || r.OtherSources.Any(s => PathEquals(p, s));
        bool Taken(string p) => exists(p) || Reserved(p);

        if (!Taken(candidate)) { reserved?.Add(candidate); return candidate; }

        switch (o.Conflict)
        {
            // "Üzerine yaz" eski çıktılar içindir. Ad aynı kuyruktaki başka bir işe ayrıldıysa ya da onun kaynağıysa
            // (film.mov ve film.mkv aynı klasördeyse) üzerine yazmak o işin dosyasını yok eder; numara eklenir.
            case ConflictPolicy.Overwrite when !Reserved(candidate):
                reserved?.Add(candidate);
                return candidate;
            case ConflictPolicy.Skip:
                return null;
            default:
                for (var i = 2; i < 10_000; i++)
                {
                    var numbered = Path.Combine(dir, $"{name}_{i}{ext}");
                    var busy = o.Conflict == ConflictPolicy.Overwrite ? Reserved(numbered) : Taken(numbered);
                    if (!busy && !IsSource(numbered)) { reserved?.Add(numbered); return numbered; }
                }
                return null;
        }
    }

    public static string ResolveDirectory(OutputRequest r, BatchOptions o)
    {
        var sourceDir = Path.GetDirectoryName(r.SourcePath) ?? "";
        if (o.Destination == DestinationMode.ReplaceSource) return sourceDir;
        var presetDir = o.PresetSubfolder ? SanitizeSegment(Clean(r.Preset.Name, o)) : null;
        var root = string.IsNullOrWhiteSpace(o.OutputRoot) ? sourceDir : o.OutputRoot;

        string dir = o.Destination switch
        {
            DestinationMode.BesideSource => Path.Combine(sourceDir, BesideFolderName(o)),
            DestinationMode.SingleFolder => root,
            DestinationMode.MirrorStructure => Path.Combine(root, RelativeSourceDir(r, sourceDir, o)),
            _ => sourceDir
        };
        if (presetDir is not null)
        {
            dir = o.Destination == DestinationMode.MirrorStructure
                ? Path.Combine(root, presetDir, RelativeSourceDir(r, sourceDir, o))
                : Path.Combine(dir, presetDir);
        }
        return dir;
    }

    /// <summary>"Kaynağın yanında" düzeninde çıktıların yazıldığı alt klasörün diskteki adı.</summary>
    public static string BesideFolderName(BatchOptions o) => SanitizeSegment(Clean(o.BesideSourceFolderName, o));

    private static string RelativeSourceDir(OutputRequest r, string sourceDir, BatchOptions o)
    {
        if (string.IsNullOrEmpty(r.SourceRoot)) return "";
        var rel = Path.GetRelativePath(r.SourceRoot, sourceDir);
        if (rel == "." || rel.StartsWith("..", StringComparison.Ordinal)) return "";
        var parts = rel.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries)
                       .Select(p => SanitizeSegment(Clean(p, o)));
        return Path.Combine(parts.ToArray());
    }

    [GeneratedRegex(@"\{(?<key>[^{}:]+)(?::(?<fmt>[^{}]+))?\}")]
    private static partial Regex TokenRegex();

    /// <summary>Birleştirilmiş çıktının adına eklenen ek.</summary>
    public static string MergedSuffix => Loc.IsTurkish ? "_birlesik" : "_merged";

    public static string RenderName(string template, OutputRequest r, BatchOptions o)
    {
        var baseName = Path.GetFileNameWithoutExtension(r.SourcePath);
        // Birleştirilmiş çıktı ilk dosyanın adını taşırsa onun dönüştürülmüş hali sanılır.
        if (r.OtherParts.Count > 0) baseName += MergedSuffix;
        var v = r.Media?.PrimaryVideo;
        var outHeight = v is null ? 0 : Transcoding.PictureGeometry.Compute(r.Settings, v).Height;

        var rendered = TokenRegex().Replace(template, m =>
        {
            var key = m.Groups["key"].Value.Trim().ToLowerInvariant();
            var fmt = m.Groups["fmt"].Success ? m.Groups["fmt"].Value : null;
            return key switch
            {
                "ad" or "name" => baseName,
                "önayar" or "onayar" or "preset" => r.Preset.Tag,
                "codec" => r.Settings.Video.Codec == VideoCodec.None ? r.Settings.Audio.Codec.ToString().ToLowerInvariant() : r.Settings.Video.Codec.ToString().ToLowerInvariant(),
                "çözünürlük" or "cozunurluk" or "resolution" => outHeight > 0 ? $"{outHeight}p" : "",
                "tarih" or "date" => r.Now.ToString(fmt ?? "yyyy-MM-dd", CultureInfo.InvariantCulture),
                "saat" or "time" => r.Now.ToString(fmt ?? "HH-mm", CultureInfo.InvariantCulture),
                "sayaç" or "sayac" or "counter" => r.Counter.ToString(fmt ?? "0", CultureInfo.InvariantCulture),
                "uzantı" or "uzanti" or "ext" => "",
                _ => m.Value
            };
        });
        // Boş etiketlerin bıraktığı "__" ve uçtaki ayırıcıları temizle
        rendered = Regex.Replace(rendered, @"[_\-\s]{2,}", m => m.Value[0].ToString()).Trim(' ', '_', '-', '.');
        return SanitizeFileName(Clean(rendered, o));
    }

    private static string Clean(string s, BatchOptions o)
    {
        if (o.TransliterateTurkish) s = Transliterate(s);
        if (o.SpacesToUnderscore) s = s.Replace(' ', '_');
        return s;
    }

    public static string Transliterate(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
        {
            sb.Append(c switch
            {
                'ı' => 'i', 'İ' => 'I', 'ş' => 's', 'Ş' => 'S', 'ğ' => 'g', 'Ğ' => 'G',
                'ü' => 'u', 'Ü' => 'U', 'ö' => 'o', 'Ö' => 'O', 'ç' => 'c', 'Ç' => 'C',
                'â' => 'a', 'Â' => 'A', 'î' => 'i', 'Î' => 'I', 'û' => 'u', 'Û' => 'U',
                _ => c
            });
        }
        return sb.ToString();
    }

    private static readonly char[] InvalidFileChars = ['<', '>', ':', '"', '/', '\\', '|', '?', '*'];
    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    /// <summary>Windows'ta geçersiz karakterleri ve ayrılmış adları (CON, NUL…) temizler.</summary>
    public static string SanitizeFileName(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (var c in name) sb.Append(c < 32 || InvalidFileChars.Contains(c) ? '_' : c);
        var result = sb.ToString().TrimEnd(' ', '.');
        if (ReservedNames.Contains(result)) result += "_";
        return result.Length > 200 ? result[..200] : result;
    }

    private static string SanitizeSegment(string segment) => SanitizeFileName(segment);

    /// <summary>Yol, verilen klasörün kendisi ya da altında mı?</summary>
    public static bool IsInside(string path, string folder)
    {
        try
        {
            var parent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
            var child = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            if (PathEquals(child, parent)) return true;
            if (!Path.EndsInDirectorySeparator(parent)) parent += Path.DirectorySeparatorChar;  // sürücü kökü zaten ayırıcıyla biter
            return child.StartsWith(parent, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException) { return false; }
    }

    /// <summary>İki yol aynı dosyayı mı gösteriyor (Windows'ta büyük/küçük harf ayrımı olmadan)?</summary>
    public static bool PathEquals(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
