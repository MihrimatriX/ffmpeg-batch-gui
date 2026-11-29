using System.IO;
using System.Windows;
using System.Windows.Threading;
using FFmpegBatchGui.App.Infrastructure;
using FFmpegBatchGui.App.Services;
using FFmpegBatchGui.App.ViewModels;
using FFmpegBatchGui.App.Views;

namespace FFmpegBatchGui.App;

public partial class App : Application
{
    private AppServices? _services;
    private MainViewModel? _main;
    private TrayIcon? _tray;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandled;

        _services = new AppServices();
        // Pencere açılmadan önce: kayıtlı görünüm açıksa ilk kare de açık çizilsin.
        AppTheme.Apply(_services.Settings.Theme);
        _main = new MainViewModel(_services);
        var window = new MainWindow { DataContext = _main };
        MainWindow = window;
        window.Show();

        // Tepsi simgesi kurulamasa da (ör. kabuk çalışmıyor) uygulama açılır; pencere o zaman hiç gizlenmez.
        try
        {
            _tray = new TrayIcon(_main, window.RestoreFromTray, window.ExitFromTray, () => window.IsVisible && window.IsActive);
            window.TrayAvailable = () => _tray.IsVisible;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or ArgumentException)
        {
            _tray = null;
        }

        // Komut satırından ya da "Birlikte aç" ile gelen dosyalar
        var startupFiles = e.Args.Where(a => File.Exists(a) || Directory.Exists(a)).ToList();

        await _main.Queue.RestoreQueueAsync();
        if (startupFiles.Count > 0) await _main.Queue.AddPathsAsync(startupFiles);
        _services.Watch.Apply(_services.Settings.WatchFolders);

        if (!_services.Locator.IsAvailable)
            _main.ShowBanner("FFmpeg bulunamadı. Ayarlar'dan tek tıkla indirebilir ya da klasörünü seçebilirsiniz.", BannerKind.Warning, "Ayarlar'a git",
                () => _main.Navigate(_main.AppSettings));
        else
            await _services.DetectEncodersAsync();
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        // Windows kapanırken onay penceresi kapanışı kilitlemesin; OnExit işleri durdurur ve kuyruğu kaydeder.
        if (MainWindow is MainWindow window) window.SkipCloseConfirmation = true;
        base.OnSessionEnding(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            AppTheme.StopWatching();
            _tray?.Dispose();
            _services?.Engine.CancelAll();
            _main?.Queue.SaveQueue();
            _services?.Dispose();
        }
        catch (IOException) { }
        base.OnExit(e);
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        var log = Path.Combine(_services?.Store.Folder ?? Path.GetTempPath(), "hata.log");
        try { File.AppendAllText(log, $"[{DateTime.Now:u}] {e.Exception}\n\n"); } catch (IOException) { }
        _main?.ShowBanner("Beklenmeyen bir hata oldu: " + e.Exception.Message, BannerKind.Warning);
        e.Handled = true;
    }
}
