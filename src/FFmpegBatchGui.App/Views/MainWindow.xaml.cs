using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using FFmpegBatchGui.App.Infrastructure;
using FFmpegBatchGui.App.ViewModels;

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

    /// <summary>Oturum kapanırken (Windows'u kapat, oturumu kapat) soru sorulmaz.</summary>
    public bool SkipCloseConfirmation { get; set; }

    /// <summary>
    /// Dönüştürme sürerken pencere kapatılırsa önce sorar; onaylanırsa işleri durdurur ve FFmpeg'in yarım
    /// dosyaları silmesini bekleyip öyle kapanır. Bekleyen dosyalar kuyrukta kalır ve bir sonraki açılışta geri gelir.
    /// </summary>
    protected override async void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || SkipCloseConfirmation || DataContext is not MainViewModel { Queue.IsRunning: true } vm) return;

        e.Cancel = true;
        var answer = MessageBox.Show(this,
            "Dönüştürme sürüyor. Çıkarsanız o an dönüştürülen dosyalar yarıda kesilir; kuyruktaki dosyalar bir sonraki açılışta geri gelir.\n\nYine de çıkılsın mı?",
            "Dönüştürme sürüyor", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes) return;

        SkipCloseConfirmation = true;
        IsEnabled = false;
        try { await vm.Queue.StopAndWaitAsync(); }
        finally { Close(); }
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
