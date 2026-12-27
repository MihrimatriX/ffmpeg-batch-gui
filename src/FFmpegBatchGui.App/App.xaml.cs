using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using FFmpegBatchGui.App.Infrastructure;
using FFmpegBatchGui.App.Services;
using FFmpegBatchGui.App.ViewModels;
using FFmpegBatchGui.App.Views;
using FFmpegBatchGui.Core.Presets;
using FFmpegBatchGui.Core.Processes;

namespace FFmpegBatchGui.App;

public partial class App : Application
{
    /// <summary>
    /// Tek kopya kilidinin adı. Kurulum paketi de çalışan kopyayı bu adla tanır (installer/FFmpegBatchGui.iss, AppMutex);
    /// biri değişirse öteki de değişmeli.
    /// </summary>
    public const string InstanceName = "FFmpegBatchGui.SingleInstance";

    private AppServices? _services;
    private MainViewModel? _main;
    private TrayIcon? _tray;
    private SingleInstance? _instance;
    private readonly List<string> _incoming = [];
    private DispatcherTimer? _incomingTimer;
    private bool _queueRestored;

    /// <summary>
    /// Açılış işleri yapılsın mı: dili ve ayarları okumak, tek kopya kilidini almak, ana pencereyi ve tepsi simgesini
    /// açmak. Yalnızca arayüz testleri kapatır (<c>new App { RunStartup = false }</c>). WPF, Application nesnesi
    /// kurulur kurulmaz OnStartup çağrısını dağıtıcının kuyruğuna koyar; Run çağrılmasa bile dağıtıcı çalışınca işler.
    /// Kapatılmazsa testler gerçek ayar klasörünü okur, ekrana ana pencereyi açar ve arayüz dilini Windows'un diline
    /// göre seçer.
    /// </summary>
    public bool RunStartup { get; init; } = true;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (!RunStartup) return;
        DispatcherUnhandledException += OnUnhandled;

        // Eski sürümlerin %AppData% altında bıraktığı ayarlar ve indirilen FFmpeg, uygulamanın kendi klasörüne
        // taşınır (bkz. AppPaths). Dil ayarı da o dosyada olduğundan dil seçilmeden önce yapılır; hedefte veri
        // varsa hiçbir şeye dokunmaz, bu yüzden ikinci bir kopyada çalışması zararsızdır.
        AppPaths.MigrateLegacy();

        // Dil her şeyden önce seçilir: ekranlar, listeler, varsayılan adlar ve sağ tık menüsünün yazısı bu dille kurulur.
        // Sayı ve tarih biçimi de dile uyar (Türkçe 1,5 GB; İngilizce 1.5 GB).
        Loc.Use(JsonStore.ReadLanguage());
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = Loc.Culture;
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.CurrentUICulture = Loc.Culture;

        // Kurulum paketinin çağırdığı, pencere açmayan komut (sağ tık menüsünü yaz ya da sil)
        if (ExplorerMenu.TryRunCommand(e.Args) is { } exitCode)
        {
            Shutdown(exitCode);
            return;
        }

        // Komut satırından, "Birlikte aç" ile ya da sağ tık menüsünden gelen dosya ve klasörler
        var startupFiles = e.Args.Where(a => File.Exists(a) || Directory.Exists(a)).Select(Path.GetFullPath).ToList();

        // Uygulama zaten açıksa dosyalar ona yollanır ve bu kopya kapanır. Ulaşılamıyorsa (öteki kopya o an
        // kapanıyor olabilir) bu kopya olağan biçimde açılır.
        _instance = new SingleInstance(InstanceName);
        if (!_instance.IsOwner)
        {
            WindowHelper.AllowForeground();
            if (await _instance.SendAsync(startupFiles, TimeSpan.FromSeconds(10)))
            {
                Shutdown();
                return;
            }
        }

        // Bu kopya tek sahip: önceki oturumdan (çökme, zorla kapatma) kalan geçici dosyalar silinir.
        if (_instance.IsOwner) AppPaths.CleanTemp();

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

        // Uygulama taşındıysa sağ tık menüsü eski yeri gösterir; sessizce düzeltilir.
        try { _services.Explorer.RepairIfMoved(); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException) { }

        // Öteki kopyalar hemen dinlenir (bekletilirlerse vazgeçip ayrı pencere açarlar); getirdikleri dosyalar,
        // kayıtlı kuyruk geri gelene kadar bekletilir ve onun arkasına eklenir.
        _instance.Received += OnFilesFromAnotherCopy;
        _instance.Listen();

        await _main.Queue.RestoreQueueAsync();
        _queueRestored = true;
        if (startupFiles.Count > 0) await _main.Queue.AddPathsAsync(startupFiles);

        if (!_services.Locator.IsAvailable)
            _main.ShowBanner(Loc.T("FFmpeg bulunamadı. Ayarlar'dan tek tıkla indirebilir ya da klasörünü seçebilirsiniz."), BannerKind.Warning, Loc.T("Ayarlar'a git"),
                () => _main.Navigate(_main.AppSettings));
        else
            await _services.DetectEncodersAsync();

        // İzleme en son başlar: uygulama kapalıyken gelen dosyalar hemen dönüştürülmeye başlar ve o sırada ekran kartı
        // kodlayıcıları algılanmış olmalıdır; yoksa hepsi işlemciyle kodlanırdı.
        _services.Watch.Apply(_services.Settings.WatchFolders);
    }

    /// <summary>
    /// Başka bir kopya açılmak istedi: pencere öne gelir, getirdiği dosyalar kuyruğa eklenir. Gezgin'de 20 dosya
    /// seçilince 20 ayrı ileti gelir; kısa bir süre biriktirilip tek seferde eklenir.
    /// </summary>
    private void OnFilesFromAnotherCopy(IReadOnlyList<string> paths) => Dispatcher.BeginInvoke(() =>
    {
        (MainWindow as MainWindow)?.RestoreFromTray();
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
            _instance?.Dispose();
            AppTheme.StopWatching();
            _tray?.Dispose();
            _services?.Engine.CancelAll();
            _main?.Queue.SaveQueue();
            _services?.Dispose();
            if (_instance?.IsOwner == true) AppPaths.CleanTemp();
        }
        catch (IOException) { }
        base.OnExit(e);
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        var log = Path.Combine(_services?.Store.Folder ?? AppPaths.Data, "hata.log");
        try { File.AppendAllText(log, $"[{DateTime.Now:u}] {e.Exception}\n\n"); } catch (IOException) { }
        _main?.ShowBanner(Loc.T("Beklenmeyen bir hata oldu: ") + e.Exception.Message, BannerKind.Warning);
        e.Handled = true;
    }
}
