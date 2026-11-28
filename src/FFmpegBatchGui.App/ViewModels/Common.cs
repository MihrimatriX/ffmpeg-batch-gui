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

public sealed partial class FilterOption(string key, string label) : ObservableObject
{
    public string Key { get; } = key;
    public string Label { get; } = label;
    [ObservableProperty] private int _count;
}

public sealed record NavItem(string Key, string Label, string Glyph, bool Indented = false);
