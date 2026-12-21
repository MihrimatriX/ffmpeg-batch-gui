using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace FFmpegBatchGui.Core.Tests;

/// <summary>
/// Ekran XAML'lerinin statik bütünlük denetimi (Windows gerektirmez).
/// Derlemede yakalanmayan StaticResource yazım/sıralama hatalarını, eksik komut bağlamalarını
/// ve yinelenen x:Name tanımlarını her ortamda yakalar.
/// </summary>
public partial class XamlIntegrityTests
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly string AppFolder = Path.Combine(RepoRoot(), "src", "FFmpegBatchGui.App");

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "FFmpegBatchGui.slnx"))) return dir.FullName;
        throw new InvalidOperationException("Depo kökü bulunamadı (FFmpegBatchGui.slnx).");
    }

    private static IEnumerable<string> Sources(string folder, string pattern)
    {
        var sep = Path.DirectorySeparatorChar;
        return Directory.EnumerateFiles(folder, pattern, SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{sep}bin{sep}") && !p.Contains($"{sep}obj{sep}"));
    }

    private static string Short(string path) => Path.GetRelativePath(AppFolder, path).Replace('\\', '/');

    [GeneratedRegex(@"x:Key=""([^""]+)""")]
    private static partial Regex ResourceKey();

    [GeneratedRegex(@"\{StaticResource\s+([^\}\s]+)\}")]
    private static partial Regex StaticRef();

    [GeneratedRegex(@"Command=""\{Binding\s+(?:Path=)?(?:DataContext\.)?([A-Za-z_][A-Za-z0-9_]*)(?:[,\s}])")]
    private static partial Regex CommandBinding();

    [GeneratedRegex(@"\[RelayCommand[^\]]*\](?:\s*\[[^\]]*\])*\s*(?:private|public|internal)\s+(?:async\s+)?[\w\.<>,\?\s]+?\s+(\w+)\s*\(")]
    private static partial Regex RelayCommandMethod();

    [GeneratedRegex(@"\bpublic\s+(?:static\s+)?(?:ICommand|IRelayCommand|IAsyncRelayCommand|RoutedUICommand)\s+(\w+)\b")]
    private static partial Regex ExplicitCommandProp();

    [Fact]
    public void Every_static_resource_is_defined_and_ordered_in_theme()
    {
        var appKeys = ResourceKey().Matches(File.ReadAllText(Path.Combine(AppFolder, "App.xaml")))
            .Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);

        // Theme.xaml bir ResourceDictionary'dir: StaticResource yalnızca kendinden önce tanımlı anahtarları görür.
        var themeLines = File.ReadAllLines(Path.Combine(AppFolder, "Themes", "Theme.xaml"));
        var seenInTheme = new HashSet<string>(appKeys, StringComparer.Ordinal);
        var problems = new List<string>();
        for (var i = 0; i < themeLines.Length; i++)
        {
            foreach (Match m in StaticRef().Matches(themeLines[i]))
                if (!seenInTheme.Contains(m.Groups[1].Value))
                    problems.Add($"Themes/Theme.xaml:{i + 1}: “{m.Groups[1].Value}” henüz tanımlanmadan StaticResource ile okunuyor.");
            foreach (Match m in ResourceKey().Matches(themeLines[i]))
                seenInTheme.Add(m.Groups[1].Value);
        }

        // Tüm ekranlardaki StaticResource başvuruları App.xaml, Theme.xaml ya da kendi kaynaklarında olmalı.
        foreach (var file in Sources(Path.Combine(AppFolder, "Views"), "*.xaml"))
        {
            var text = File.ReadAllText(file);
            var local = ResourceKey().Matches(text).Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
            foreach (Match m in StaticRef().Matches(text))
            {
                var key = m.Groups[1].Value;
                if (!seenInTheme.Contains(key) && !local.Contains(key))
                    problems.Add($"{Short(file)}: “{key}” StaticResource olarak tanımlı değil.");
            }
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void Every_xaml_file_parses_cleanly_with_unique_names()
    {
        var problems = new List<string>();
        var files = Sources(AppFolder, "*.xaml").ToList();
        Assert.True(files.Count >= 10, $"Beklenenden az XAML dosyası bulundu ({files.Count}).");

        foreach (var file in files)
        {
            var doc = XDocument.Load(file);
            // Şablon (ControlTemplate/DataTemplate) içi kendi ad kapsamına sahiptir; yalnızca doğrudan ekran kapsamı denetlenir.
            var rootScopeNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (var el in doc.Descendants())
            {
                if (el.Ancestors().Any(a => a.Name.LocalName is "ControlTemplate" or "DataTemplate")) continue;
                var name = (string?)el.Attribute(Xaml + "Name");
                if (name is not null && !rootScopeNames.Add(name))
                    problems.Add($"{Short(file)}: x:Name=\"{name}\" aynı kapsamda birden fazla kez tanımlı.");
            }
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void Every_command_bound_in_views_exists_on_a_view_model()
    {
        var commands = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in Sources(AppFolder, "*.cs"))
        {
            var code = File.ReadAllText(file);
            foreach (Match m in RelayCommandMethod().Matches(code))
            {
                var name = m.Groups[1].Value;
                if (name.EndsWith("Async", StringComparison.Ordinal)) name = name[..^5];
                commands.Add(name + "Command");
            }
            foreach (Match m in ExplicitCommandProp().Matches(code))
                commands.Add(m.Groups[1].Value);
        }
        Assert.True(commands.Count > 30, $"Yalnızca {commands.Count} komut bulundu.");

        var missing = new List<string>();
        foreach (var file in Sources(Path.Combine(AppFolder, "Views"), "*.xaml"))
        {
            var text = File.ReadAllText(file);
            foreach (Match m in CommandBinding().Matches(text))
            {
                var name = m.Groups[1].Value;
                if (!commands.Contains(name))
                    missing.Add($"{Short(file)}: “{name}” hiçbir ViewModel'de tanımlı değil.");
            }
        }

        Assert.True(missing.Count == 0, string.Join(Environment.NewLine, missing));
    }
}
