using System.Windows;
using System.Windows.Controls;
using FFmpegBatchGui.App.ViewModels;

namespace FFmpegBatchGui.App.Views;

public partial class SettingsView : UserControl
{
    public SettingsView() => InitializeComponent();

    /// <summary>Soldaki bölüm adına tıklayınca o bölüme kaydır ve etkin işaretle.</summary>
    private void OnSectionClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: SettingSectionViewModel section }) return;
        (DataContext as SettingsViewModel)?.SetActiveSection(section);
        if (SectionList.ItemContainerGenerator.ContainerFromItem(section) is FrameworkElement container)
        {
            var offset = container.TransformToAncestor(Scroller).Transform(new Point(0, 0)).Y + Scroller.VerticalOffset - 20;
            Scroller.ScrollToVerticalOffset(Math.Max(0, offset));
        }
    }

    private bool _followLog = true;

    /// <summary>Günlük uzadıkça sonu görünür kalır; kullanıcı yukarı kaydırıp okuyorsa yerinde durur.</summary>
    private void OnLogScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.ExtentHeightChange == 0 && e.ViewportHeightChange == 0) _followLog = e.VerticalOffset >= e.ExtentHeight - e.ViewportHeight - 8;
        else if (_followLog) ((TextBox)sender).ScrollToEnd();
    }

    /// <summary>Kaydırıldıkça ekranda en üstte duran bölümü sol menüde vurgular.</summary>
    private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (DataContext is not SettingsViewModel vm || Scroller.ActualHeight <= 0) return;
        var visible = vm.Sections.Where(s => s.IsVisible).ToList();
        if (visible.Count == 0) return;

        // En alta ulaşıldıysa son bölümü vurgula (kısa son bölümde tepesi 60px'in üstüne hiç çıkmayabilir).
        if (Scroller.ScrollableHeight > 0 && Scroller.VerticalOffset >= Scroller.ScrollableHeight - 4)
        {
            vm.SetActiveSection(visible[^1]);
            return;
        }

        SettingSectionViewModel? active = visible[0];
        foreach (var section in visible)
        {
            if (SectionList.ItemContainerGenerator.ContainerFromItem(section) is not FrameworkElement { IsVisible: true } container) continue;
            var y = container.TransformToAncestor(Scroller).Transform(new Point(0, 0)).Y;
            if (y <= 64) active = section;
            else break;
        }
        vm.SetActiveSection(active);
    }
}

public sealed class SettingTemplateSelector : DataTemplateSelector
{
    public DataTemplate? Segmented { get; set; }
    public DataTemplate? Dropdown { get; set; }
    public DataTemplate? Toggle { get; set; }
    public DataTemplate? Number { get; set; }
    public DataTemplate? Slider { get; set; }
    public DataTemplate? Text { get; set; }
    public DataTemplate? File { get; set; }

    public override DataTemplate? SelectTemplate(object item, DependencyObject container) => item switch
    {
        SettingItemViewModel { Kind: SettingKind.Segmented } => Segmented,
        SettingItemViewModel { Kind: SettingKind.Dropdown } => Dropdown,
        SettingItemViewModel { Kind: SettingKind.Toggle } => Toggle,
        SettingItemViewModel { Kind: SettingKind.Number } => Number,
        SettingItemViewModel { Kind: SettingKind.Slider } => Slider,
        SettingItemViewModel { Kind: SettingKind.Text } => Text,
        SettingItemViewModel { Kind: SettingKind.File } => File,
        _ => base.SelectTemplate(item, container)
    };
}
