using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using FFmpegBatchGui.App.Infrastructure;

namespace FFmpegBatchGui.App.Views;

public partial class MainWindow : Window
{
    public static readonly RoutedCommand FocusSearch = new();

    public MainWindow()
    {
        InitializeComponent();
        CommandBindings.Add(new CommandBinding(FocusSearch, (_, _) => { GlobalSearchBox.Focus(); GlobalSearchBox.SelectAll(); }));
        StateChanged += (_, _) => UpdateMaximizeState();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (WindowHelper.ApplyBackdrop(this))
        {
            // Mica görünsün diye kabuk (başlık + menü) yarı saydam; içerik kartı opak kalır
            Root.Background = new SolidColorBrush(Color.FromArgb(0xB8, 0x14, 0x14, 0x16));
            WindowChrome.SetWindowChrome(this, new WindowChrome
            {
                CaptionHeight = 48,
                ResizeBorderThickness = new Thickness(6),
                GlassFrameThickness = new Thickness(-1),
                CornerRadius = new CornerRadius(0),
                UseAeroCaptionButtons = false
            });
        }
        WindowHelper.EnableSnapLayouts(this, MaxButton);
        UpdateMaximizeState();
    }

    private void UpdateMaximizeState()
    {
        var max = WindowState == WindowState.Maximized;
        Root.Margin = max ? WindowHelper.MaximizedPadding() : new Thickness(0);
        MaxButton.Content = max ? "" : "";
        MaxButton.ToolTip = max ? "Önceki boyutuna getir" : "Ekranı kapla";
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Maximize_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
