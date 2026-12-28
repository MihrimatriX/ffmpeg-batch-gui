using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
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
        if (_bound is not null)
        {
            _bound.ReselectRequested -= OnReselectRequested;
            _bound.PropertyChanged -= OnModelChanged;
        }
        _bound = vm;
        if (_bound is not null)
        {
            _bound.ReselectRequested += OnReselectRequested;
            _bound.PropertyChanged += OnModelChanged;
            FitPanel();
        }
    }

    // ------------------------------------------------------------ ayrıntı paneli

    /// <summary>Panel açıkken listeye kalan en az yükseklik: üç satır.</summary>
    private const double LeastList = 200;
    /// <summary>Panelin en az yüksekliği: sekmeler ve birkaç satır metin.</summary>
    private const double LeastPanel = 148;
    private const double DefaultPanel = 240;
    private const double PanelKeyStep = 24;

    /// <summary>
    /// Panele kullanıcının istediği yüksekliği verir, listeye üç satır bırakacak kadar. Pencere küçülünce panel daralır,
    /// büyüyünce istenen yüksekliğe döner. Pencere ikisine birden yetmiyorsa panel en az yüksekliğinde kalır.
    /// </summary>
    private void FitPanel()
    {
        if (Vm is not { } vm || ListGrid.ActualHeight <= 0) return;
        var rows = ListGrid.RowDefinitions;
        var room = ListGrid.ActualHeight - rows[0].ActualHeight - rows[1].ActualHeight - rows[3].ActualHeight - rows[5].ActualHeight;
        var height = Math.Round(Math.Clamp(vm.DetailsHeight, LeastPanel, Math.Max(LeastPanel, room - LeastList)));
        if (DetailPanel.Height != height) DetailPanel.Height = height;
    }

    private void OnListSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.HeightChanged) FitPanel();
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(QueueViewModel.DetailsOpen)) return;
        FitPanel();
        // Açılan panel listeyi kısaltır; ayrıntısı istenen satır panelin arkasında kalmasın.
        if (Vm is { DetailsOpen: true, SelectedJob: { } job })
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => { if (JobList.Items.Contains(job)) JobList.ScrollIntoView(job); });
    }

    private void ResizePanel(double height)
    {
        if (Vm is not { } vm) return;
        vm.DetailsHeight = height;
        FitPanel();
        vm.DetailsHeight = DetailPanel.Height;   // sınırın ötesine sürüklenen pay birikmesin
    }

    private void OnPanelEdgeDrag(object sender, DragDeltaEventArgs e) => ResizePanel(DetailPanel.ActualHeight - e.VerticalChange);

    private void OnPanelEdgeReleased(object sender, DragCompletedEventArgs e) => Vm?.SaveDetailsHeight();

    private void OnPanelEdgeReset(object sender, MouseButtonEventArgs e)
    {
        ResizePanel(DefaultPanel);
        Vm?.SaveDetailsHeight();
    }

    private void OnPanelEdgeKey(object sender, KeyEventArgs e)
    {
        var step = e.Key switch { Key.Up => PanelKeyStep, Key.Down => -PanelKeyStep, _ => 0 };
        if (step == 0) return;
        ResizePanel(DetailPanel.ActualHeight + step);
        Vm?.SaveDetailsHeight();
        e.Handled = true;
    }

    // ------------------------------------------------------------ sürükleyerek sıralama

    /// <summary>Kuyruk satırlarının sürüklendiğini belirten veri biçimi; dışarıdan sürüklenen dosyalarla karışmaz.</summary>
    private const string RowFormat = "FFmpegBatchGui.KuyrukSatirlari";
    /// <summary>Listenin üst ve alt kenarında, sürüklerken kaydırmayı başlatan şeridin yüksekliği.</summary>
    private const double ScrollEdge = 28;

    private Point? _pressedAt;
    private JobViewModel? _pressedRow;
    private bool _selectOnRelease;

    private void OnListPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        _pressedAt = null;
        _pressedRow = null;
        _selectOnRelease = false;
        // Düğmeye (tek tıkla düzeltme), kaydırma çubuğuna ya da çift tıklamaya karışılmaz.
        if (e.ClickCount > 1 || RowOf(e.OriginalSource) is not { DataContext: JobViewModel row } item || IsInteractive(e.OriginalSource, item)) return;

        _pressedAt = e.GetPosition(JobList);
        _pressedRow = row;
        // Dosya Gezgini'ndeki gibi: seçili birkaç satırdan birine basınca seçim hemen düşmez. Sürüklenirse hepsi
        // birlikte taşınır; sürüklemeden bırakılırsa yalnızca basılan satır seçili kalır.
        if (item.IsSelected && JobList.SelectedItems.Count > 1 && Keyboard.Modifiers == ModifierKeys.None)
        {
            _selectOnRelease = true;
            item.Focus();
            e.Handled = true;
        }
    }

    private void OnListPreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_selectOnRelease && _pressedRow is { } row)
        {
            JobList.SelectedItems.Clear();
            JobList.SelectedItem = row;
        }
        _pressedAt = null;
        _pressedRow = null;
        _selectOnRelease = false;
    }

    private void OnListDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (RowOf(e.OriginalSource) is not { DataContext: JobViewModel row } item || IsInteractive(e.OriginalSource, item)) return;
        Vm?.OpenRowSettingsCommand.Execute(row);
        e.Handled = true;
    }

    private void OnListPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_pressedAt is not { } start || _pressedRow is not { } row || e.LeftButton != MouseButtonState.Pressed) return;
        var now = e.GetPosition(JobList);
        if (Math.Abs(now.X - start.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(now.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance) return;

        // Basılan satır seçiliyse seçimin tamamı, değilse (Ctrl ile seçimden çıkarılmışsa) yalnızca o satır taşınır.
        var rows = JobList.SelectedItems.Contains(row) ? JobList.SelectedItems.OfType<JobViewModel>().ToList() : [row];
        _pressedAt = null;
        _pressedRow = null;
        _selectOnRelease = false;
        JobList.ReleaseMouseCapture();   // liste, basılı tutup gezdirmeyi "seçimi genişlet" sayar; sürükleme başlarken bırakılır
        try { DragDrop.DoDragDrop(JobList, new DataObject(RowFormat, rows), DragDropEffects.Move); }
        finally { HideDropLine(); }
    }

    private void OnListDragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(RowFormat)) return;   // dosya sürükleniyor: aşağıdaki OnDragOver bakar
        e.Handled = true;
        var point = e.GetPosition(JobList);
        ScrollNearEdge(point);
        if (DropTargetAt(point) is var (target, after))
        {
            e.Effects = DragDropEffects.Move;
            ShowDropLine(target, after);
        }
        else
        {
            e.Effects = DragDropEffects.None;
            HideDropLine();
        }
    }

    private void OnListDragLeave(object sender, DragEventArgs e) => HideDropLine();

    private void OnListDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(RowFormat) is not List<JobViewModel> rows) return;   // dosyalar: aşağıdaki OnDrop
        e.Handled = true;
        var target = DropTargetAt(e.GetPosition(JobList));
        HideDropLine();
        if (target is var (item, after) && item.DataContext is JobViewModel row) Vm?.MoveRows(rows, row, after);
    }

    /// <summary>
    /// Verilen noktaya bırakılırsa satırların hangi satırın önüne ya da arkasına gireceği: imleç satırın üst
    /// yarısındaysa önüne, alt yarısındaysa arkasına. Son satırın altındaki boşluk "en sona" demektir.
    /// </summary>
    /// <param name="point">Listeye göre konum.</param>
    public (ListBoxItem Row, bool After)? DropTargetAt(Point point)
    {
        ListBoxItem? last = null;
        foreach (var item in JobList.Items)
        {
            // Sanallaştırma: ekranda olmayan satırların kabı yoktur.
            if (JobList.ItemContainerGenerator.ContainerFromItem(item) is not ListBoxItem { IsVisible: true } row) continue;
            var bounds = BoundsOf(row);
            if (point.Y < bounds.Top) return (row, false);
            if (point.Y < bounds.Bottom) return (row, point.Y >= bounds.Top + bounds.Height / 2);
            last = row;
        }
        return last is null ? null : (last, true);
    }

    private Rect BoundsOf(ListBoxItem row) => row.TransformToAncestor(JobList).TransformBounds(new Rect(row.RenderSize));

    private void ShowDropLine(ListBoxItem row, bool after)
    {
        var bounds = BoundsOf(row);
        var y = Math.Clamp((after ? bounds.Bottom : bounds.Top) - DropLine.Height / 2, 0, Math.Max(0, JobList.ActualHeight - DropLine.Height));
        DropLine.Margin = new Thickness(DropLine.Margin.Left, y, DropLine.Margin.Right, 0);
        DropLine.Visibility = Visibility.Visible;
    }

    private void HideDropLine() => DropLine.Visibility = Visibility.Collapsed;

    /// <summary>Sürüklerken imleç listenin kenarına gelince liste o yöne kayar (uzun kuyrukta hedefe ulaşabilmek için).</summary>
    private void ScrollNearEdge(Point point)
    {
        if (FindChild<ScrollViewer>(JobList) is not { } scroll) return;
        if (point.Y < ScrollEdge) scroll.LineUp();
        else if (point.Y > JobList.ActualHeight - ScrollEdge) scroll.LineDown();
    }

    private static T? FindChild<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) return match;
            if (FindChild<T>(child) is { } deeper) return deeper;
        }
        return null;
    }

    /// <summary>Tıklanan öğeden yukarı çıkarak içinde bulunduğu satırı bulur. Metin parçaları (Run) görsel ağaçta değildir.</summary>
    private static ListBoxItem? RowOf(object source)
    {
        for (var d = source as DependencyObject; d is not null; d = ParentOf(d))
            if (d is ListBoxItem row) return row;
        return null;
    }

    private static bool IsInteractive(object source, ListBoxItem row)
    {
        for (var d = source as DependencyObject; d is not null && !ReferenceEquals(d, row); d = ParentOf(d))
            if (d is ButtonBase or TextBoxBase or Thumb) return true;
        return false;
    }

    private static DependencyObject? ParentOf(DependencyObject d) =>
        d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);

    // ------------------------------------------------------------ dışarıdan dosya bırakma

    private void OnDragOver(object sender, DragEventArgs e)
    {
        var files = e.Data.GetDataPresent(DataFormats.FileDrop);
        e.Effects = files ? DragDropEffects.Copy : DragDropEffects.None;
        // Bırakılabileceği görünsün: örtü yalnızca dışarıdan dosya sürüklenirken çıkar (satır sürüklemede değil).
        DropOverlay.Visibility = files ? Visibility.Visible : Visibility.Collapsed;
        e.Handled = true;
    }

    /// <summary>
    /// İmleç bir alt öğeden ötekine geçerken de "ayrıldı" olayı gelir; örtü ancak imleç ekranın dışına çıkınca
    /// kaldırılır, yoksa sürükleme boyunca yanıp söner.
    /// </summary>
    private void OnDragLeave(object sender, DragEventArgs e)
    {
        var at = e.GetPosition(this);
        if (at.X <= 0 || at.Y <= 0 || at.X >= ActualWidth || at.Y >= ActualHeight) DropOverlay.Visibility = Visibility.Collapsed;
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        DropOverlay.Visibility = Visibility.Collapsed;
        if (Vm is null || e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
        await Vm.AddPathsAsync(paths);
    }

    /// <summary>"Sırala" düğmesi menüsünü tıklamayla açar (menü, düğmenin sağ tık menüsü olarak tanımlıdır).</summary>
    private void OnSortClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { ContextMenu: { } menu } button) return;
        menu.PlacementTarget = button;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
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
