using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using FFmpegBatchGui.App.ViewModels;

namespace FFmpegBatchGui.App.Views;

public partial class QueueView : UserControl
{
    /// <summary>Kuyruk satırlarının sürüklendiğini belirten veri biçimi; dışarıdan sürüklenen dosyalarla karışmaz.</summary>
    private static readonly DataFormat<List<JobViewModel>> RowFormat =
        DataFormat.CreateInProcessFormat<List<JobViewModel>>("FFmpegBatchGui.KuyrukSatirlari");
    /// <summary>Listenin üst ve alt kenarında, sürüklerken kaydırmayı başlatan şeridin yüksekliği.</summary>
    private const double ScrollEdge = 28;
    private const double DragThreshold = 4;

    private QueueViewModel? _bound;
    private bool _reselecting;

    public QueueView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Bind(DataContext as QueueViewModel);
        AttachedToVisualTree += (_, _) => Bind(DataContext as QueueViewModel);
        DetachedFromVisualTree += (_, _) => Bind(null);

        // Tünelden: liste basışı seçime çevirmeden önce görmek gerekir (çoklu seçimi sürüklerken seçim düşmesin).
        JobList.AddHandler(PointerPressedEvent, OnListPointerPressed, RoutingStrategies.Tunnel);
        JobList.AddHandler(PointerMovedEvent, OnListPointerMoved, RoutingStrategies.Tunnel);
        JobList.AddHandler(PointerReleasedEvent, OnListPointerReleased, RoutingStrategies.Tunnel);
        JobList.SelectionChanged += OnSelectionChanged;
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DragLeaveEvent, (_, _) => HideDropLine());
        AddHandler(DragDrop.DropEvent, OnDrop);
    }

    private QueueViewModel? Vm => DataContext as QueueViewModel;

    /// <summary>Görünüm modeli görünümden uzun yaşar. Abonelik sızmasın.</summary>
    private void Bind(QueueViewModel? vm)
    {
        if (ReferenceEquals(vm, _bound)) return;
        if (_bound is not null) _bound.ReselectRequested -= OnReselectRequested;
        _bound = vm;
        if (_bound is not null) _bound.ReselectRequested += OnReselectRequested;
    }

    // ------------------------------------------------------------ sürükleyerek sıralama

    private PointerPressedEventArgs? _press;
    private Point _pressedAt;
    private JobViewModel? _pressedRow;
    private bool _selectOnRelease;

    private void OnListPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _press = null;
        _pressedRow = null;
        _selectOnRelease = false;
        var point = e.GetCurrentPoint(JobList);
        // Düğmeye (tek tıkla düzeltme), kaydırma çubuğuna ya da çift tıklamaya karışılmaz.
        if (!point.Properties.IsLeftButtonPressed || e.ClickCount > 1) return;
        if (RowOf(e.Source) is not { DataContext: JobViewModel row } item || IsInteractive(e.Source, item)) return;

        _press = e;
        _pressedAt = point.Position;
        _pressedRow = row;
        // Dosya Gezgini'ndeki gibi: seçili birkaç satırdan birine basınca seçim hemen düşmez. Sürüklenirse hepsi
        // birlikte taşınır; sürüklemeden bırakılırsa yalnızca basılan satır seçili kalır.
        if (item.IsSelected && JobList.SelectedItems?.Count > 1 && e.KeyModifiers == KeyModifiers.None)
        {
            _selectOnRelease = true;
            item.Focus();
            e.Handled = true;
        }
    }

    private void OnListPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_selectOnRelease && _pressedRow is { } row && JobList.SelectedItems is { } selected)
        {
            selected.Clear();
            selected.Add(row);
        }
        _press = null;
        _pressedRow = null;
        _selectOnRelease = false;
    }

    private async void OnListPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_press is not { } press || _pressedRow is not { } row) return;
        var now = e.GetPosition(JobList);
        if (Math.Abs(now.X - _pressedAt.X) < DragThreshold && Math.Abs(now.Y - _pressedAt.Y) < DragThreshold) return;

        // Basılan satır seçiliyse seçimin tamamı, değilse (Ctrl ile seçimden çıkarılmışsa) yalnızca o satır taşınır.
        var selected = JobList.SelectedItems?.OfType<JobViewModel>().ToList() ?? [];
        List<JobViewModel> rows = selected.Contains(row) ? selected : [row];
        _press = null;
        _pressedRow = null;
        _selectOnRelease = false;

        var data = new DataTransfer();
        data.Add(DataTransferItem.Create(RowFormat, rows));
        try { await DragDrop.DoDragDropAsync(press, data, DragDropEffects.Move); }
        finally { HideDropLine(); }
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.Handled = true;
        if (!e.DataTransfer.Contains(RowFormat))
        {
            e.DragEffects = e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;
            return;
        }
        var point = e.GetPosition(JobList);
        ScrollNearEdge(point);
        if (new Rect(JobList.Bounds.Size).Contains(point) && DropTargetAt(point) is var (target, after))
        {
            e.DragEffects = DragDropEffects.Move;
            ShowDropLine(target, after);
        }
        else
        {
            e.DragEffects = DragDropEffects.None;
            HideDropLine();
        }
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        HideDropLine();
        if (Vm is not { } vm) return;
        e.Handled = true;
        if (e.DataTransfer.TryGetValue(RowFormat) is { } rows)
        {
            if (DropTargetAt(e.GetPosition(JobList)) is var (item, after) && item.DataContext is JobViewModel row) vm.MoveRows(rows, row, after);
            return;
        }
        var paths = e.DataTransfer.TryGetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>().ToArray();
        if (paths is { Length: > 0 }) await vm.AddPathsAsync(paths);
    }

    /// <summary>
    /// Verilen noktaya bırakılırsa satırların hangi satırın önüne ya da arkasına gireceği: imleç satırın üst
    /// yarısındaysa önüne, alt yarısındaysa arkasına. Son satırın altındaki boşluk "en sona" demektir.
    /// </summary>
    /// <param name="point">Listeye göre konum.</param>
    public (ListBoxItem Row, bool After)? DropTargetAt(Point point)
    {
        ListBoxItem? last = null;
        // Sanallaştırma: yalnızca ekrandaki satırların kabı vardır; geri dönüşüme ayrılanlar gizlidir.
        foreach (var row in JobList.GetRealizedContainers().OfType<ListBoxItem>().Where(c => c.IsVisible).OrderBy(c => BoundsOf(c).Top))
        {
            var bounds = BoundsOf(row);
            if (point.Y < bounds.Top) return (row, false);
            if (point.Y < bounds.Bottom) return (row, point.Y >= bounds.Top + bounds.Height / 2);
            last = row;
        }
        return last is null ? null : (last, true);
    }

    private Rect BoundsOf(Control row) =>
        row.TranslatePoint(default, JobList) is { } p ? new Rect(p, row.Bounds.Size) : default;

    private void ShowDropLine(ListBoxItem row, bool after)
    {
        var bounds = BoundsOf(row);
        var y = Math.Clamp((after ? bounds.Bottom : bounds.Top) - DropLine.Height / 2, 0, Math.Max(0, JobList.Bounds.Height - DropLine.Height));
        DropLine.Margin = new Thickness(DropLine.Margin.Left, y, DropLine.Margin.Right, 0);
        DropLine.IsVisible = true;
    }

    private void HideDropLine() => DropLine.IsVisible = false;

    /// <summary>Sürüklerken imleç listenin kenarına gelince liste o yöne kayar (uzun kuyrukta hedefe ulaşabilmek için).</summary>
    private void ScrollNearEdge(Point point)
    {
        if (JobList.FindDescendantOfType<ScrollViewer>() is not { } scroll) return;
        if (point.Y < ScrollEdge) scroll.LineUp();
        else if (point.Y > JobList.Bounds.Height - ScrollEdge) scroll.LineDown();
    }

    private static ListBoxItem? RowOf(object? source) => (source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);

    private static bool IsInteractive(object? source, ListBoxItem row)
    {
        for (var v = source as Visual; v is not null && !ReferenceEquals(v, row); v = v.GetVisualParent())
            if (v is Button or TextBox or Thumb or ScrollBar) return true;
        return false;
    }

    // ------------------------------------------------------------ seçim

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_reselecting) Vm?.SetSelection(JobList.SelectedItems?.OfType<JobViewModel>() ?? []);
    }

    /// <summary>Satırlar taşınınca liste seçimi düşürür; çoklu seçimi geri kurar ve taşınan satırı görünür tutar.</summary>
    private void OnReselectRequested(IReadOnlyList<JobViewModel> rows)
    {
        if (JobList.SelectedItems is not { } selected) return;
        _reselecting = true;
        try
        {
            selected.Clear();
            foreach (var row in rows)
                if (JobList.Items.Contains(row)) selected.Add(row);
        }
        finally { _reselecting = false; }
        Vm?.SetSelection(selected.OfType<JobViewModel>());
        if (rows.Count > 0 && JobList.Items.Contains(rows[0])) JobList.ScrollIntoView(rows[0]);
    }
}
