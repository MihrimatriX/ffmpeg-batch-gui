using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace FFmpegBatchGui.App.Views;

/// <summary>
/// Önizleme ekranı. Bölme çizgisi ve "gerçek boyut" yalnızca görünümün işidir; görünüm modeli bunları bilmez.
/// İki resim üst üste durur; üstteki (çıktı) çizginin sağında kalan kısmıyla gösterilir.
/// </summary>
public partial class PreviewView : UserControl
{
    private double _split = 0.5;
    private TopLevel? _topLevel;

    public PreviewView()
    {
        InitializeComponent();
        Stage.SizeChanged += (_, _) => UpdateSplit();
        Stage.PointerPressed += (_, e) =>
        {
            e.Pointer.Capture(Stage);
            MoveSplitTo(e.GetPosition(Stage));
        };
        Stage.PointerMoved += (_, e) =>
        {
            if (ReferenceEquals(e.Pointer.Captured, Stage)) MoveSplitTo(e.GetPosition(Stage));
        };
        Stage.PointerReleased += (_, e) => e.Pointer.Capture(null);
        ActualSize.IsCheckedChanged += (_, _) => ApplySizing();
        // Yeni kare geldi (başka an, başka ayar): gerçek boyut görünümünde ölçü ona göre yenilenir.
        AfterImage.PropertyChanged += (_, e) => { if (e.Property == Image.SourceProperty) ApplySizing(); };
    }

    /// <summary>Pencere başka ölçekli bir ekrana taşınırsa "bir resim pikseli = bir ekran pikseli" yeniden kurulur.</summary>
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _topLevel = TopLevel.GetTopLevel(this);
        if (_topLevel is not null) _topLevel.ScalingChanged += OnScalingChanged;
        ApplySizing();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_topLevel is not null) _topLevel.ScalingChanged -= OnScalingChanged;
        _topLevel = null;
    }

    private void OnScalingChanged(object? sender, EventArgs e) => ApplySizing();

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
        var width = Stage.Bounds.Width;
        var height = Stage.Bounds.Height;
        if (width <= 0 || height <= 0) return;
        var x = Math.Round(width * _split);
        AfterImage.Clip = new RectangleGeometry(new Rect(x, 0, Math.Max(0, width - x), height));
        // Tutamak çizginin ortasındadır; kenarlarda yarısı dışarıda kalır.
        Divider.Margin = new Thickness(x - Divider.Width / 2, 0, 0, 0);
    }

    private void MoveSplitTo(Point point)
    {
        if (Stage.Bounds.Width > 0) Split = point.X / Stage.Bounds.Width;
    }

    /// <summary>
    /// Sığdır: resim pencereye göre büyür ya da küçülür. Gerçek boyut: bir resim pikseli bir ekran pikseline denk
    /// gelir (ekran ölçeği %150 olsa da), büyükse kaydırılır; yumuşatma yapılmaz, kodlama kusurları olduğu gibi görünür.
    /// </summary>
    private void ApplySizing()
    {
        var actual = ActualSize.IsChecked == true;
        var scale = _topLevel?.RenderScaling ?? 1;
        foreach (var image in new[] { BeforeImage, AfterImage })
        {
            if (actual && image.Source is Bitmap bitmap)
            {
                image.Width = bitmap.PixelSize.Width / scale;
                image.Height = bitmap.PixelSize.Height / scale;
                image.Stretch = Stretch.Fill;
                RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.None);
            }
            else
            {
                image.ClearValue(WidthProperty);
                image.ClearValue(HeightProperty);
                image.Stretch = Stretch.Uniform;
                RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.HighQuality);
            }
        }
        var bars = actual ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        Scroller.HorizontalScrollBarVisibility = bars;
        Scroller.VerticalScrollBarVisibility = bars;
    }
}
