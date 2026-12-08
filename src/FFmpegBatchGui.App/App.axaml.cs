using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using FFmpegBatchGui.App.Infrastructure;
using FFmpegBatchGui.App.Services;
using FFmpegBatchGui.App.ViewModels;
using FFmpegBatchGui.App.Views;
using FFmpegBatchGui.Core.Processes;

namespace FFmpegBatchGui.App;

public partial class App : Application
{
    /// <summary>
    /// Tek kopya kilidinin adı. Kurulum paketi de çalışan kopyayı bu adla tanır (installer/FFmpegBatchGui.iss, AppMutex);
    /// biri değişirse öteki de değişmeli.
    /// </summary>
    public const string InstanceName = "FFmpegBatchGui.SingleInstance";

    /// <summary>Tek kopya kilidi; <see cref="Program.Main"/> alır. Testlerde yoktur.</summary>
    internal static SingleInstance? Instance { get; set; }

    /// <summary>Komut satırından gelen dosya ve klasörler.</summary>
    internal static IReadOnlyList<string> StartupFiles { get; set; } = [];

    /// <summary>
    /// Açılış işleri yapılsın mı: ayarları okumak, ana pencereyi ve tepsi simgesini açmak, kuyruğu geri yüklemek.
    /// Yalnızca arayüz testleri kapatır; kapatılmazsa testler gerçek ayar klasörünü okur.
    /// </summary>
    public static bool RunStartup { get; set; } = true;

    private AppServices? _services;
    private MainViewModel? _main;
    private MainWindow? _window;
    private Infrastructure.TrayIcon? _tray;
    private readonly List<string> _incoming = [];
    private DispatcherTimer? _incomingTimer;
    private bool _queueRestored;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override async void OnFrameworkInitializationCompleted()
    {
        base.OnFrameworkInitializationCompleted();
        if (!RunStartup || ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop) return;
        desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
        desktop.Exit += (_, _) => OnExit();
        // Windows kapanırken onay penceresi kapanışı kilitlemesin; çıkışta işler durdurulur ve kuyruk kaydedilir.
        desktop.ShutdownRequested += (_, _) => { if (_window is not null) _window.SkipCloseConfirmation = true; };
        Dispatcher.UIThread.UnhandledException += OnUnhandled;

        _services = new AppServices();
        // Pencere açılmadan önce: kayıtlı görünüm açıksa ilk kare de açık çizilsin.
        AppTheme.Apply(_services.Settings.Theme);
        _main = new MainViewModel(_services);
        _window = new MainWindow { DataContext = _main };
        desktop.MainWindow = _window;

        // Tepsi simgesi kurulamasa da (ör. kabuk çalışmıyor) uygulama açılır; pencere o zaman hiç gizlenmez.
        try
        {
            var window = _window;
            _tray = new Infrastructure.TrayIcon(_main, window.RestoreFromTray, window.ExitFromTray, () => window.IsVisible && window.IsActive);
            window.TrayAvailable = () => _tray.IsVisible;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or ArgumentException)
        {
            _tray = null;
        }

        // Uygulama taşındıysa sağ tık menüsü eski yeri gösterir; sessizce düzeltilir.
        try { _services.Explorer.RepairIfMoved(); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException) { }

        // Öteki kopyalar hemen dinlenir (bekletilirlerse vazgeçip ayrı pencere açarlar); getirdikleri dosyalar,
        // kayıtlı kuyruk geri gelene kadar bekletilir ve onun arkasına eklenir.
        if (Instance is { } instance)
        {
            instance.Received += OnFilesFromAnotherCopy;
            instance.Listen();
        }

        await _main.Queue.RestoreQueueAsync();
        _queueRestored = true;
        if (StartupFiles.Count > 0) await _main.Queue.AddPathsAsync(StartupFiles);
        _services.Watch.Apply(_services.Settings.WatchFolders);

        if (!_services.Locator.IsAvailable)
            _main.ShowBanner(Loc.T("FFmpeg bulunamadı. Ayarlar'dan tek tıkla indirebilir ya da klasörünü seçebilirsiniz."), BannerKind.Warning, Loc.T("Ayarlar'a git"),
                () => _main.Navigate(_main.AppSettings));
        else
            await _services.DetectEncodersAsync();
    }

    /// <summary>
    /// Başka bir kopya açılmak istedi: pencere öne gelir, getirdiği dosyalar kuyruğa eklenir. Gezgin'de 20 dosya
    /// seçilince 20 ayrı ileti gelir; kısa bir süre biriktirilip tek seferde eklenir.
    /// </summary>
    private void OnFilesFromAnotherCopy(IReadOnlyList<string> paths) => Dispatcher.UIThread.Post(() =>
    {
        _window?.RestoreFromTray();
        if (paths.Count == 0 || _main is null) return;

        _incoming.AddRange(paths);
        if (_incomingTimer is null)
        {
            _incomingTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            _incomingTimer.Tick += async (_, _) =>
            {
                if (!_queueRestored) return;    // açılış sürüyor: bir sonraki vuruşta yeniden bakılır
                _incomingTimer.Stop();
                var batch = _incoming.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                _incoming.Clear();
                _main.Navigate(_main.Queue);
                await _main.Queue.AddPathsAsync(batch);
            };
        }
        _incomingTimer.Stop();
        _incomingTimer.Start();
    });

    private void OnExit()
    {
        try
        {
            Instance?.Dispose();
            _tray?.Dispose();
            _services?.Engine.CancelAll();
            _main?.Queue.SaveQueue();
            _services?.Dispose();
        }
        catch (IOException) { }
    }

    private void OnUnhandled(object? sender, DispatcherUnhandledExceptionEventArgs e)
    {
        var log = Path.Combine(_services?.Store.Folder ?? Path.GetTempPath(), "hata.log");
        try { File.AppendAllText(log, $"[{DateTime.Now:u}] {e.Exception}\n\n"); } catch (IOException) { }
        _main?.ShowBanner(Loc.T("Beklenmeyen bir hata oldu: ") + e.Exception.Message, BannerKind.Warning);
        e.Handled = true;
    }
}
