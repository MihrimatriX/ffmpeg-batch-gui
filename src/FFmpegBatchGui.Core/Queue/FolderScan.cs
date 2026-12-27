using System.Text.RegularExpressions;
using FFmpegBatchGui.Core.Models;
using FFmpegBatchGui.Core.Output;
using FFmpegBatchGui.Core.Probing;

namespace FFmpegBatchGui.Core.Queue;

/// <param name="Files">Kuyruğa eklenecek dosyalar.</param>
/// <param name="Own">Ayrılanlar: uygulamanın çıktıları ve sakladığı orijinaller.</param>
public sealed record FolderScanResult(IReadOnlyList<string> Files, IReadOnlyList<string> Own);

/// <summary>
/// Eklenen klasördeki video ve ses dosyalarını bulur; uygulamanın kendi ürettiklerini ayırır. Arşiv yerinde
/// küçültülürken klasörde çıktılar ve <c>ad.orijinal.uzantı</c> dosyaları birikir; klasör ikinci kez eklendiğinde
/// bunlar kuyruğa girerse saklanan orijinaller bir daha dönüştürülür.
/// <para>
/// Uygulamanın kendi dosyaları önce kayıttan (<see cref="FileLedger"/>) tanınır. Kayıt tutulmadan önce yazılmış
/// olanlar için adlara da bakılır. Eklenen klasörün kendi adı sayılmaz: "Dönüştürülenler" klasörünü doğrudan ekleyen
/// kişi onu istiyordur.
/// </para>
/// </summary>
public static partial class FolderScan
{
    [GeneratedRegex(@"_\d+$")]
    private static partial Regex NumberSuffix();

    public static FolderScanResult Scan(string root, BatchOptions options, Func<string, bool> isOwnFile)
    {
        List<string> files = [], own = [];
        try
        {
            var folders = OwnFolderNames(options);
            // "Dönüştürülenler" klasörünü doğrudan ekleyen kişi çıktıları istiyordur; kayıtlı olmaları onları elemez.
            var wantsOutputs = folders.Contains(Path.GetFileName(Path.TrimEndingDirectorySeparator(root)));
            var archive = string.IsNullOrWhiteSpace(options.ArchiveFolder) || OutputPathResolver.IsInside(root, options.ArchiveFolder) ? null : options.ArchiveFolder;
            foreach (var file in Directory.EnumerateFiles(root, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
                         .Where(MediaProbe.IsMediaFile)
                         .Where(f => !f.Contains(".part.", StringComparison.OrdinalIgnoreCase))
                         .OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase))
            {
                var ours = IsKeptOriginal(file)
                           || Path.GetRelativePath(root, Path.GetDirectoryName(file)!).Split(Path.DirectorySeparatorChar).Any(folders.Contains)
                           || (archive is not null && OutputPathResolver.IsInside(file, archive))
                           || (!wantsOutputs && isOwnFile(file));
                (ours ? own : files).Add(file);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return new FolderScanResult(files, own);
    }

    /// <summary>Orijinalin yerine yazılırken saklanan dosya mı: <c>film.orijinal.mkv</c>, <c>film.orijinal_2.mkv</c>?</summary>
    public static bool IsKeptOriginal(string path)
    {
        var stem = NumberSuffix().Replace(Path.GetFileNameWithoutExtension(path), "");
        // Arayüz dili sonradan değişmiş olabilir: iki dildeki ek de tanınır.
        return new[] { ".orijinal", Loc.Translate(".orijinal") }.Any(s => stem.Length > s.Length && stem.EndsWith(s, StringComparison.OrdinalIgnoreCase));
    }

    private static HashSet<string> OwnFolderNames(BatchOptions o)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Dönüştürülenler", Loc.Translate("Dönüştürülenler"), OutputPathResolver.BesideFolderName(o)
        };
        // "Arşiv" herkesin kullandığı bir addır; yalnızca uygulama orijinalleri oraya taşıyorsa kendi klasörü sayılır.
        if (o.Source == SourceAction.MoveToArchive && string.IsNullOrWhiteSpace(o.ArchiveFolder))
            names.UnionWith(["Arşiv", Loc.Translate("Arşiv")]);
        names.Remove("");
        names.Remove(".");
        return names;
    }
}
