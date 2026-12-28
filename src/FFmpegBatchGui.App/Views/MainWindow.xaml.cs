using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Controls;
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
        StateChanged += (_, _) => OnWindowStateChanged();
        PreviewKeyDown += OnWindowPreviewKeyDown;
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || DataContext is not MainViewModel vm) return;
        // Metin kutusu ya da açık bir açılır liste kendi Escape davranışını kullanır.
        if (Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase or ComboBox or ComboBoxItem) return;
        if (vm.CanGoBack)
        {
            vm.GoBack();
            e.Handled = true;
        }
    }

    /// <summary>
    /// Sayfa değişti: yeni sayfa kısa sürede belirir. Olay alt öğelerden de kabarır (önizlemedeki kareler de
    /// "hedef güncellendi" bildirir); yalnızca sayfa yuvasının kendi bağlaması dikkate alınır.
    /// </summary>
    private void OnPageChanged(object? sender, System.Windows.Data.DataTransferEventArgs e)
    {
        if (!ReferenceEquals(e.TargetObject, PageHost) || e.Property != ContentControl.ContentProperty) return;
        PageHost.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120)));
    }

    private void OnBannerUpdated(object? sender, System.Windows.Data.DataTransferEventArgs e)
    {
        if (!ReferenceEquals(e.TargetObject, Banner) || e.Property != VisibilityProperty || Banner.Visibility != Visibility.Visible) return;
        var ease = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut };
        Banner.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });
        BannerShift.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty,
            new System.Windows.Media.Animation.DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (WindowHelper.ApplyBackdrop(this))
        {
            // Mica görünsün diye kabuk (başlık + menü) yarı saydam; içerik kartı opak kalır.
            // Renk paletten okunur: tema değişince kabuk da değişir.
            Root.SetResourceReference(Panel.BackgroundProperty, "ShellGlassBrush");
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
        ApplyTextMode(System.Windows.Media.VisualTreeHelper.GetDpi(this));
        UpdateMaximizeState();
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        ApplyTextMode(newDpi);
    }

    /// <summary>
    /// "Display" kipi harfleri tam piksele oturtur: %100 ölçekte keskin durur, yüksek ölçekte harf aralarını bozar.
    /// %125 ve üstünde yazı tipinin kendi aralıkları ("Ideal") kullanılır.
    /// </summary>
    private void ApplyTextMode(DpiScale dpi) => System.Windows.Media.TextOptions.SetTextFormattingMode(this,
        dpi.DpiScaleX >= 1.25 ? System.Windows.Media.TextFormattingMode.Ideal : System.Windows.Media.TextFormattingMode.Display);

    /// <summary>Oturum kapanırken (Windows'u kapat, oturumu kapat) soru sorulmaz.</summary>
    public bool SkipCloseConfirmation { get; set; }

    // ------------------------------------------------------------ sistem tepsisi

    private WindowState _stateBeforeMinimize = WindowState.Normal;
    private bool _exitRequested;

    /// <summary>
    /// Tepsi simgesi gerçekten görünüyor mu. Pencere yalnızca bu doğruyken gizlenir: simge yoksa gizlenen
    /// pencereyi geri getirmenin yolu kalmazdı.
    /// </summary>
    public Func<bool> TrayAvailable { get; set; } = () => false;

    /// <summary>Pencere tepside mi (görev çubuğunda da yok).</summary>
    public bool IsInTray { get; private set; }

    private void OnWindowStateChanged()
    {
        UpdateMaximizeState();
        if (WindowState != WindowState.Minimized)
        {
            _stateBeforeMinimize = WindowState;
            return;
        }
        if (DataContext is MainViewModel { MinimizeToTray: true } && TrayAvailable()) HideToTray();
    }

    private void HideToTray()
    {
        IsInTray = true;
        Hide();
        (DataContext as MainViewModel)?.NotifyHiddenToTray();
    }

    /// <summary>Pencereyi tepsiden (ya da simge durumundan) geri getirir ve öne alır.</summary>
    public void RestoreFromTray()
    {
        IsInTray = false;
        Show();
        if (WindowState == WindowState.Minimized) WindowState = _stateBeforeMinimize;
        Activate();
    }

    /// <summary>Tepsi menüsündeki "Çıkış": pencere tepsiye gizlenmez, gerçekten kapanır (dönüştürme sürüyorsa sorarak).</summary>
    public void ExitFromTray()
    {
        // Onay penceresinin sahibi görünür olmalı; yoksa soru arkada kalır.
        if (DataContext is MainViewModel { Queue.IsRunning: true }) RestoreFromTray();
        _exitRequested = true;
        Close();
    }

    /// <summary>
    /// Dönüştürme sürerken pencere kapatılırsa önce sorar; onaylanırsa işleri durdurur ve FFmpeg'in yarım
    /// dosyaları silmesini bekleyip öyle kapanır. Bekleyen dosyalar kuyrukta kalır ve bir sonraki açılışta geri gelir.
    /// </summary>
    protected override async void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        var exiting = _exitRequested;
        _exitRequested = false;
        if (e.Cancel || SkipCloseConfirmation || DataContext is not MainViewModel { Queue.IsRunning: true } vm) return;

        e.Cancel = true;
        // Ayar açıksa pencere kapanır ama dönüştürme tepside sürer. Tepsi menüsündeki "Çıkış" ise gerçekten çıkmaktır.
        if (!exiting && vm.CloseToTray && TrayAvailable())
        {
            HideToTray();
            return;
        }
        var answer = MessageBox.Show(this,
            Loc.T("Dönüştürme sürüyor. Çıkarsanız o an dönüştürülen dosyalar yarıda kesilir; kuyruktaki dosyalar bir sonraki açılışta geri gelir.\n\nYine de çıkılsın mı?"),
            Loc.T("Dönüştürme sürüyor"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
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
        MaxButton.ToolTip = max ? Loc.T("Önceki boyutuna getir") : Loc.T("Ekranı kapla");
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Maximize_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
