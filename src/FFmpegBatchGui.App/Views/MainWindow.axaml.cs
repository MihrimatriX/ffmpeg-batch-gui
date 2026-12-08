using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using FFmpegBatchGui.App.Infrastructure;
using FFmpegBatchGui.App.ViewModels;

namespace FFmpegBatchGui.App.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        // Ctrl+K / Ctrl+F: arama kutusu. Tünelden yakalanır: odak bir listedeyken de çalışsın.
        AddHandler(KeyDownEvent, OnShortcut, RoutingStrategies.Tunnel);
        Closing += OnClosing;
        TransparencyLevelHint = [WindowTransparencyLevel.Mica, WindowTransparencyLevel.None];
        Opened += (_, _) =>
        {
            if (ActualTransparencyLevel == WindowTransparencyLevel.Mica)
            {
                // Mica görünsün diye kabuk (başlık + menü) yarı saydam; içerik kartı opak kalır.
                Background = Brushes.Transparent;
                Root.Bind(Panel.BackgroundProperty, Root.GetResourceObservable("ShellGlassBrush"));
            }
            UpdateMaximizeButton();
            UpdateTaskbar();
        };
    }

    private void OnShortcut(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.Control || e.Key is not (Key.K or Key.F)) return;
        GlobalSearchBox.Focus();
        GlobalSearchBox.SelectAll();
        e.Handled = true;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == WindowStateProperty) OnWindowStateChanged();
    }

    private void UpdateMaximizeButton()
    {
        var max = WindowState == WindowState.Maximized;
        MaxButton.Content = max ? "" : "";
        ToolTip.SetTip(MaxButton, max ? Loc.T("Önceki boyutuna getir") : Loc.T("Ekranı kapla"));
    }

    private void Minimize_Click(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Maximize_Click(object? sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Close_Click(object? sender, RoutedEventArgs e) => Close();

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is MainViewModel vm) vm.PropertyChanged += OnViewModelChanged;
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.IsRunning) or nameof(MainViewModel.IsPaused) or nameof(MainViewModel.OverallProgress))
            UpdateTaskbar();
    }

    /// <summary>Görev çubuğu simgesindeki ilerleme: dönüştürme sürerken dolar, duraklayınca sarıya döner.</summary>
    private void UpdateTaskbar()
    {
        if (DataContext is MainViewModel vm) WindowHelper.SetTaskbarProgress(this, vm.IsRunning, vm.IsPaused, vm.OverallProgress);
    }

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
        if (MaxButton is not null) UpdateMaximizeButton();   // XAML yüklenirken de çağrılır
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
    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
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
        var yes = await Ui.ConfirmAsync(this, Loc.T("Dönüştürme sürüyor"),
            Loc.T("Dönüştürme sürüyor. Çıkarsanız o an dönüştürülen dosyalar yarıda kesilir; kuyruktaki dosyalar bir sonraki açılışta geri gelir.\n\nYine de çıkılsın mı?"),
            Loc.T("Çıkış"), Loc.T("Vazgeç"));
        if (!yes) return;

        SkipCloseConfirmation = true;
        IsEnabled = false;
        try { await vm.Queue.StopAndWaitAsync(); }
        finally { Close(); }
    }
}
