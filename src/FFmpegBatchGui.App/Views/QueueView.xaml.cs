using System.Windows;
using System.Windows.Controls;
using FFmpegBatchGui.App.ViewModels;

namespace FFmpegBatchGui.App.Views;

public partial class QueueView : UserControl
{
    private QueueViewModel? _bound;
    private bool _reselecting;

    public QueueView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Bind(DataContext as QueueViewModel);
        Unloaded += (_, _) => Bind(null);
        Loaded += (_, _) => Bind(DataContext as QueueViewModel);
    }

    private QueueViewModel? Vm => DataContext as QueueViewModel;

    /// <summary>Görünüm her sayfa geçişinde yeniden oluşturulur; görünüm modeli ise yaşar. Abonelik sızmasın.</summary>
    private void Bind(QueueViewModel? vm)
    {
        if (ReferenceEquals(vm, _bound)) return;
        if (_bound is not null) _bound.ReselectRequested -= OnReselectRequested;
        _bound = vm;
        if (_bound is not null) _bound.ReselectRequested += OnReselectRequested;
    }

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

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_reselecting) Vm?.SetSelection(JobList.SelectedItems.OfType<JobViewModel>());
    }

    /// <summary>Satırlar taşınınca liste seçimi düşürür; çoklu seçimi geri kurar ve taşınan satırı görünür tutar.</summary>
    private void OnReselectRequested(IReadOnlyList<JobViewModel> rows)
    {
        _reselecting = true;
        try
        {
            JobList.SelectedItems.Clear();
            foreach (var row in rows)
                if (JobList.Items.Contains(row)) JobList.SelectedItems.Add(row);
        }
        finally { _reselecting = false; }
        Vm?.SetSelection(JobList.SelectedItems.OfType<JobViewModel>());
        if (rows.Count > 0 && JobList.Items.Contains(rows[0])) JobList.ScrollIntoView(rows[0]);
    }
}
