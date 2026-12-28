using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace FFmpegBatchGui.Core.Tests;

/// <summary>
/// Koyu ve açık renk paletlerinin denetimi. Dosyalar arayüz projesindedir ama burada düz metin olarak okunur;
/// böylece test Windows gerektirmez ve her ortamda çalışır. Ekranlar renkleri DynamicResource ile okur ve
/// DynamicResource eksik anahtarda hata vermez, yalnızca rengi boş bırakır: yazım hatasını ve bir palete
/// eklenip ötekinde unutulan rengi yakalayacak başka bir şey yoktur.
/// </summary>
public class ThemePaletteTests
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly string AppFolder = Path.Combine(RepoRoot(), "src", "FFmpegBatchGui.App");

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "FFmpegBatchGui.slnx"))) return dir.FullName;
        throw new InvalidOperationException("Depo kökü bulunamadı (FFmpegBatchGui.slnx).");
    }

    /// <summary>Paletteki fırçalar: anahtar → renk (#AARRGGBB).</summary>
    private static Dictionary<string, string> Palette(string name) =>
        XDocument.Load(Path.Combine(AppFolder, "Themes", $"Colors.{name}.xaml")).Root!
            .Elements().Where(e => e.Name.LocalName == "SolidColorBrush")
            .ToDictionary(e => (string)e.Attribute(Xaml + "Key")!, e => (string)e.Attribute("Color")!);

    private static IEnumerable<string> Sources(string pattern)
    {
        var separator = Path.DirectorySeparatorChar;
        return Directory.EnumerateFiles(AppFolder, pattern, SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{separator}bin{separator}") && !p.Contains($"{separator}obj{separator}"))
            .Where(p => !Path.GetFileName(p).StartsWith("Colors.", StringComparison.Ordinal));
    }

    private static string Short(string path) => Path.GetRelativePath(AppFolder, path).Replace('\\', '/');

    [Fact]
    public void Both_palettes_define_the_same_brushes()
    {
        var dark = Palette("Dark");
        var light = Palette("Light");

        Assert.NotEmpty(dark);
        Assert.Empty(dark.Keys.Except(light.Keys));
        Assert.Empty(light.Keys.Except(dark.Keys));
        foreach (var (key, color) in dark.Concat(light))
            Assert.True(Regex.IsMatch(color, "^#[0-9A-Fa-f]{8}$"), $"{key}: renk #AARRGGBB biçiminde olmalı, “{color}” yazılmış.");
    }

    [Fact]
    public void Every_colour_the_screens_ask_for_exists_in_the_palette()
    {
        var palette = Palette("Dark").Keys.ToHashSet();
        var problems = new List<string>();
        var asked = new HashSet<string>();

        foreach (var file in Sources("*.xaml"))
        {
            var text = File.ReadAllText(file);
            foreach (Match m in Regex.Matches(text, @"\{DynamicResource (\w+)\}"))
            {
                asked.Add(m.Groups[1].Value);
                if (!palette.Contains(m.Groups[1].Value)) problems.Add($"{Short(file)}: “{m.Groups[1].Value}” palette yok.");
            }
            // Sabit başvuru rengi ilk yüklemede dondurur; tema değişince o öğe eski renkte kalırdı.
            foreach (Match m in Regex.Matches(text, @"\{StaticResource (\w+)\}"))
                if (palette.Contains(m.Groups[1].Value))
                    problems.Add($"{Short(file)}: “{m.Groups[1].Value}” StaticResource ile okunuyor; DynamicResource olmalı.");
        }
        foreach (var file in Sources("*.cs"))
            foreach (Match m in Regex.Matches(File.ReadAllText(file), @"SetResourceReference\([^,]+,\s*""(\w+)""\)"))
            {
                asked.Add(m.Groups[1].Value);
                if (!palette.Contains(m.Groups[1].Value)) problems.Add($"{Short(file)}: “{m.Groups[1].Value}” palette yok.");
            }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
        // Tarama gerçekten bir şey bulmuş olmalı (klasör taşınırsa test sessizce boş geçmesin).
        Assert.True(asked.Count > 30, $"Yalnızca {asked.Count} renk başvurusu bulundu.");
        // Kullanılmayan renk palette kalmasın: iki dosyada birden bakımı yapılan ölü bir satır olurdu.
        Assert.Empty(palette.Except(asked));
    }

    /// <summary>Yazı rengi → üzerinde durduğu zeminler. Ekranlarda gerçekten birlikte kullanılan çiftlerdir.</summary>
    private static readonly (string Text, string[] Backgrounds)[] TextPairs =
    [
        ("TextBrush", ["ShellBrush", "ContentBrush", "CardBrush", "PanelBrush", "SurfaceBrush", "SurfaceHoverBrush", "SunkenBrush", "InsetBrush",
            "InputBrush", "SelectedRowBrush", "SegmentSelectedBrush", "NavSelectedBrush", "HoverBrush", "RowHoverBrush", "PillBrush",
            "BorderStrongBrush", "BannerInfoBrush", "BannerSuccessBrush", "BannerWarningBrush"]),
        ("SoftTextBrush", ["PanelBrush", "HoverBrush"]),
        ("Text2Brush", ["ShellBrush", "ContentBrush", "CardBrush", "PanelBrush", "SurfaceBrush", "SunkenBrush", "InsetBrush", "ChipBrush", "HoverBrush", "FlagBrush"]),
        // SurfaceBrush: menüdeki kısayol yazısı; InputBrush: giriş kutusundaki yer tutucu
        ("Text3Brush", ["ShellBrush", "ContentBrush", "CardBrush", "PanelBrush", "SunkenBrush", "InsetBrush", "SurfaceBrush", "InputBrush"]),
        ("AccentBrush", ["ShellBrush", "ContentBrush", "CardBrush", "PanelBrush"]),
        ("AccentTextBrush", ["AccentBrush", "AccentHoverBrush"]),
        ("AccentSoftTextBrush", ["AccentSoftBrush", "PillBrush"]),
        ("CodeTextBrush", ["CodeBrush", "FlagBrush", "CardBrush", "PanelBrush"]),
        ("SuccessTextBrush", ["SuccessSoftBrush"]),
        ("WarningTextBrush", ["WarningSoftBrush"]),
        ("ErrorTextBrush", ["ErrorSoftBrush"]),
        ("ErrorButtonTextBrush", ["ErrorButtonBrush"]),
        ("PauseTextBrush", ["PauseSoftBrush"]),
        ("ExpertTextBrush", ["ExpertSoftBrush"])
    ];

    /// <summary>Yazı olmayan işaretler (ilerleme çubuğu, anahtarın topu): zeminden ayırt edilmeleri yeter.</summary>
    private static readonly (string Mark, string[] Backgrounds)[] MarkPairs =
    [
        // Banner…Brush: bildirimin başındaki simge
        ("AccentBrush", ["TrackBrush", "PillBrush", "BannerInfoBrush", "SurfaceHoverBrush"]),
        ("SuccessBrush", ["TrackBrush", "PanelBrush", "BannerSuccessBrush"]),
        ("WarningBrush", ["TrackBrush", "PanelBrush", "BannerWarningBrush"]),
        ("PauseTextBrush", ["TrackBrush"]),
        ("Text2Brush", ["StrongTrackBrush"])
    ];

    [Theory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void Text_stays_readable_on_its_background(string name)
    {
        var palette = Palette(name);
        var problems = new List<string>();

        void Check(string front, string back, double least)
        {
            var ratio = Contrast(palette[front], palette[back]);
            if (ratio < least)
                problems.Add($"{name}: {front} / {back} = {ratio.ToString("0.00", CultureInfo.InvariantCulture)} (en az {least.ToString("0.0", CultureInfo.InvariantCulture)})");
        }

        // WCAG 2.1 AA: yazı 4,5:1, yazı olmayan arayüz öğeleri 3:1.
        foreach (var (text, backgrounds) in TextPairs)
            foreach (var background in backgrounds) Check(text, background, 4.5);
        foreach (var (mark, backgrounds) in MarkPairs)
            foreach (var background in backgrounds) Check(mark, background, 3.0);

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void Contrast_follows_the_wcag_formula()
    {
        Assert.Equal(21.0, Contrast("#FF000000", "#FFFFFFFF"), 2);
        Assert.Equal(1.0, Contrast("#FF777777", "#FF777777"), 2);
        // #767676, beyaz üzerinde 4,5:1 sınırını geçen en açık gri olarak bilinir.
        Assert.InRange(Contrast("#FF767676", "#FFFFFFFF"), 4.5, 4.6);
    }

    private static double Contrast(string a, string b)
    {
        var (x, y) = (Luminance(a), Luminance(b));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    private static double Luminance(string color)
    {
        double Channel(int offset)
        {
            var c = int.Parse(color.AsSpan(offset, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255.0;
            return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        // "#AARRGGBB": saydamlık paletlerde hep FF'tir (yarı saydam tek fırça yazı zemini olarak kullanılmaz).
        return 0.2126 * Channel(3) + 0.7152 * Channel(5) + 0.0722 * Channel(7);
    }
}
