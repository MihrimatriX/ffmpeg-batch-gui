using Avalonia.Controls;
using Avalonia.Interactivity;
using FFmpegBatchGui.App.ViewModels;

namespace FFmpegBatchGui.App.Views;

public partial class ExportView : UserControl
{
    public ExportView() => InitializeComponent();
}

public partial class PresetsView : UserControl
{
    public PresetsView() => InitializeComponent();

    private void OnMetaChanged(object? sender, RoutedEventArgs e) => (DataContext as PresetsViewModel)?.SaveMeta();
}

public partial class HistoryView : UserControl
{
    public HistoryView() => InitializeComponent();
}

public partial class AppSettingsView : UserControl
{
    public AppSettingsView() => InitializeComponent();
}
