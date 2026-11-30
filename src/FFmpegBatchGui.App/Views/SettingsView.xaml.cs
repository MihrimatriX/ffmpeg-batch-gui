using System.Windows;
using System.Windows.Controls;
using FFmpegBatchGui.App.ViewModels;

namespace FFmpegBatchGui.App.Views;

public partial class SettingsView : UserControl
{
    public SettingsView() => InitializeComponent();

    /// <summary>Soldaki bölüm adına tıklayınca o bölüme kaydır.</summary>
    private void OnSectionClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: SettingSectionViewModel section }) return;
        if (SectionList.ItemContainerGenerator.ContainerFromItem(section) is FrameworkElement container)
        {
            var offset = container.TransformToAncestor(Scroller).Transform(new Point(0, 0)).Y + Scroller.VerticalOffset - 20;
            Scroller.ScrollToVerticalOffset(Math.Max(0, offset));
        }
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
