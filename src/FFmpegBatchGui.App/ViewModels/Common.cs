using CommunityToolkit.Mvvm.ComponentModel;

namespace FFmpegBatchGui.App.ViewModels;

/// <summary>Segment, çip ve açılır listelerde gösterilen seçenek.</summary>
public sealed record OptionItem(string Label, object? Value, string? Hint = null)
{
    public override string ToString() => Label;
}

public interface ISearchable
{
    string SearchText { get; set; }
    string SearchPlaceholder { get; }
}

public interface INavigator
{
    void Navigate(object page);
    void GoBack();
    void ShowBanner(string message, BannerKind kind = BannerKind.Info, string? actionLabel = null, Action? action = null);
}

public enum BannerKind { Info, Success, Warning }

/// <summary>Tepsi menüsünün bir satırı; <see cref="Run"/> yoksa ayırıcı çizgidir.</summary>
/// <param name="Default">Simgeye tıklanınca çalışan satır; menüde kalın yazılır.</param>
public sealed record TrayMenuItem(string Text, Action? Run, bool Enabled = true, bool Default = false)
{
    public static TrayMenuItem Separator { get; } = new("", null);
    public bool IsSeparator => Run is null;
}

/// <summary>Tepsi simgesinin göstereceği Windows bildirimi.</summary>
/// <param name="EvenWhenActive">Pencere öndeyken de gösterilir (pencerenin kendisi gizlenirken).</param>
public sealed record TrayToast(string Title, string Text, bool Warning, bool EvenWhenActive = false);

public sealed partial class FilterOption(string key, string label) : ObservableObject
{
    public string Key { get; } = key;
    public string Label { get; } = label;
    [ObservableProperty] private int _count;
    public override string ToString() => Label;
}

// Liste öğeleri ekran okuyucuda ToString() ile okunur: tür adı değil, yazısı okunsun.
public sealed record NavItem(string Key, string Label, string Glyph)
{
    public override string ToString() => Label;
}
