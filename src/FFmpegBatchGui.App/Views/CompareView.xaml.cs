using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using FFmpegBatchGui.App.ViewModels;

namespace FFmpegBatchGui.App.Views;

/// <summary>Karşılaştırma ekranı. Bölme çizgisinin yeri yalnızca görünümün işidir; görünüm modeli bilmez.</summary>
public partial class CompareView : UserControl
{
    private double _split = 0.5;

    public CompareView() => InitializeComponent();

    /// <summary>Çizginin yeri: 0 = tamamı yeni, 1 = tamamı eski video.</summary>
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
        if (width <= 0) return;
        var x = Math.Round(width * _split);
        AfterImage.Clip = new RectangleGeometry(new Rect(x, 0, Math.Max(0, width - x), Stage.ActualHeight));
        Divider.Margin = new Thickness(x - Divider.Width / 2, 0, 0, 0);
    }

    private void OnStageSizeChanged(object sender, SizeChangedEventArgs e) => UpdateSplit();

    private void OnStageMouseDown(object sender, MouseButtonEventArgs e)
    {
        Focus();
        Stage.CaptureMouse();
        Split = e.GetPosition(Stage).X / Stage.ActualWidth;
    }

    private void OnStageMouseMove(object sender, MouseEventArgs e)
    {
        if (Stage.IsMouseCaptured) Split = e.GetPosition(Stage).X / Stage.ActualWidth;
    }

    private void OnStageMouseUp(object sender, MouseButtonEventArgs e) => Stage.ReleaseMouseCapture();

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // Odaktaki düğme ya da anahtar Boşluk'u kendisi kullanır.
        if (e.Key != Key.Space || e.IsRepeat || Keyboard.FocusedElement is ButtonBase or ListBoxItem) return;
        (DataContext as CompareViewModel)?.PlayPauseCommand.Execute(null);
        e.Handled = true;
    }
}
