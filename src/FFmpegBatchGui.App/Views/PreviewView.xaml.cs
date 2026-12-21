using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FFmpegBatchGui.App.Views;

/// <summary>
/// Önizleme ekranı. Bölme çizgisi ve "gerçek boyut" yalnızca görünümün işidir; görünüm modeli bunları bilmez.
/// İki resim üst üste durur; üstteki (çıktı) çizginin sağında kalan kısmıyla gösterilir.
/// </summary>
public partial class PreviewView : UserControl
{
    private readonly bool _ready;
    private double _split = 0.5;
    private double? _splitBeforeSpace;

    public PreviewView()
    {
        InitializeComponent();
        _ready = true;
    }

    /// <summary>Çizginin yeri: 0 = tamamı çıktı, 1 = tamamı kaynak.</summary>
    public double Split
    {
        get => _split;
        set
        {
            _split = Math.Clamp(value, 0, 1);
            UpdateSplit();
        }
    }

    private void UpdateSplit()
    {
        var width = Stage.ActualWidth;
        var height = Stage.ActualHeight;
        if (width <= 0 || height <= 0) return;
        var x = Math.Round(width * _split);
        AfterImage.Clip = new RectangleGeometry(new Rect(x, 0, Math.Max(0, width - x), height));
        // Tutamak çizginin ortasındadır; kenarlarda yarısı dışarıda kalır.
        Divider.Margin = new Thickness(x - Divider.Width / 2, 0, 0, 0);
        // Çizgi ortadan belirgin biçimde uzaklaştıysa "50 / 50" sıfırlama düğmesi görünür.
        CenterSplitBtn.Visibility = Math.Abs(_split - 0.5) > 0.04 && DataContext is ViewModels.PreviewViewModel { HasFrames: true }
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void OnStageSizeChanged(object sender, SizeChangedEventArgs e) => UpdateSplit();

    private void OnStageMouseDown(object sender, MouseButtonEventArgs e)
    {
        Focus();
        if (e.ClickCount == 2)
        {
            ActualSize.IsChecked = ActualSize.IsChecked != true;
            e.Handled = true;
            return;
        }
        Stage.CaptureMouse();
        MoveSplitTo(e.GetPosition(Stage));
    }

    private void OnStageMouseMove(object sender, MouseEventArgs e)
    {
        if (Stage.IsMouseCaptured) MoveSplitTo(e.GetPosition(Stage));
    }

    private void OnStageMouseUp(object sender, MouseButtonEventArgs e) => Stage.ReleaseMouseCapture();

    private void MoveSplitTo(Point point)
    {
        if (Stage.ActualWidth > 0) Split = point.X / Stage.ActualWidth;
    }

    private void OnShowSourceClick(object sender, RoutedEventArgs e) => Split = 1.0;
    private void OnCenterSplitClick(object sender, RoutedEventArgs e) => Split = 0.5;
    private void OnShowOutputClick(object sender, RoutedEventArgs e) => Split = 0.0;

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase or Slider) return;
        if (e.Key == Key.Space && !e.IsRepeat && _splitBeforeSpace is null)
        {
            _splitBeforeSpace = _split;
            Split = 1.0;
            e.Handled = true;
        }
        else if (e.Key is Key.Left or Key.Right)
        {
            var step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 0.01 : 0.05;
            Split += e.Key == Key.Right ? step : -step;
            e.Handled = true;
        }
    }

    private void OnPreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space && _splitBeforeSpace is { } saved)
        {
            _splitBeforeSpace = null;
            Split = saved;
            e.Handled = true;
        }
    }

    private void OnActualSizeChanged(object sender, RoutedEventArgs e) => ApplySizing();

    /// <summary>Yeni kare geldi (başka an, başka ayar): gerçek boyut görünümünde ölçü ona göre yenilenir.</summary>
    private void OnFrameUpdated(object? sender, DataTransferEventArgs e) => ApplySizing();

    /// <summary>Pencere başka ölçekli bir ekrana taşınırsa "bir resim pikseli = bir ekran pikseli" yeniden kurulur.</summary>
    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        ApplySizing();
    }

    /// <summary>
    /// Sığdır: resim pencereye göre büyür ya da küçülür. Gerçek boyut: bir resim pikseli bir ekran pikseline denk
    /// gelir (ekran ölçeği %150 olsa da), büyükse kaydırılır; yumuşatma yapılmaz, kodlama kusurları olduğu gibi görünür.
    /// </summary>
    private void ApplySizing()
    {
        if (!_ready) return;    // XAML yüklenirken gelen bildirim: adlı öğelerin hepsi henüz bağlanmamış olabilir
        var actual = ActualSize.IsChecked == true;
        var dpi = VisualTreeHelper.GetDpi(this);
        foreach (var image in new[] { BeforeImage, AfterImage })
        {
            if (actual && image.Source is BitmapSource bitmap)
            {
                image.Width = bitmap.PixelWidth / dpi.DpiScaleX;
                image.Height = bitmap.PixelHeight / dpi.DpiScaleY;
                image.Stretch = Stretch.Fill;
                RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);
            }
            else
            {
                image.ClearValue(WidthProperty);
                image.ClearValue(HeightProperty);
                image.Stretch = Stretch.Uniform;
                RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            }
        }
        Scroller.HorizontalScrollBarVisibility = actual ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        Scroller.VerticalScrollBarVisibility = actual ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
    }
}
