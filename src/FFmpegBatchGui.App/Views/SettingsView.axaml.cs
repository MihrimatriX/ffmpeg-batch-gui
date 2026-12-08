using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Interactivity;
using Avalonia.Metadata;
using FFmpegBatchGui.App.ViewModels;

namespace FFmpegBatchGui.App.Views;

public partial class SettingsView : UserControl
{
    public SettingsView() => InitializeComponent();

    /// <summary>Soldaki bölüm adına tıklayınca o bölüme kaydır.</summary>
    private void OnSectionClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: SettingSectionViewModel section }) return;
        if (SectionList.ContainerFromItem(section) is { } container && container.TranslatePoint(default, SettingsContent) is { } top)
            Scroller.Offset = new Vector(Scroller.Offset.X, Math.Max(0, top.Y));
    }
}

/// <summary>Ayar satırının düzenleyicisi: ayarın türüne (<see cref="SettingKind"/>) göre şablon seçer.</summary>
public sealed class SettingTemplateSelector : IDataTemplate
{
    [Content] public Dictionary<string, IDataTemplate> Templates { get; } = [];

    public Control? Build(object? param) =>
        param is SettingItemViewModel item && Templates.TryGetValue(item.Kind.ToString(), out var template) ? template.Build(param) : null;

    public bool Match(object? data) => data is SettingItemViewModel;
}
