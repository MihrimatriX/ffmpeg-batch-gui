using System.Windows;
using System.Windows.Controls;
using FFmpegBatchGui.App.ViewModels;

namespace FFmpegBatchGui.App.Views;

public partial class QueueView : UserControl
{
    public QueueView() => InitializeComponent();

    private QueueViewModel? Vm => DataContext as QueueViewModel;

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (Vm is null || e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
        await Vm.AddPathsAsync(paths);
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e) =>
        Vm?.SetSelection(JobList.SelectedItems.OfType<JobViewModel>());
}
