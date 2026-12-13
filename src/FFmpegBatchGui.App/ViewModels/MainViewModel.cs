using System.Diagnostics;
using System.IO;
using System.Media;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FFmpegBatchGui.App.Infrastructure;
using FFmpegBatchGui.App.Services;
using FFmpegBatchGui.Core.Models;
using FFmpegBatchGui.Core.Queue;

namespace FFmpegBatchGui.App.ViewModels;

/// <summary>Kabuk: gezinme, başlık çubuğu araması, durum göstergesi, bildirim bandı.</summary>
public sealed partial class MainViewModel : ObservableObject, INavigator
{
    private readonly AppServices _services;
    private readonly Stack<object> _back = new();
    private readonly DispatcherTimer _bannerTimer = new() { Interval = TimeSpan.FromSeconds(6) };
    private Action? _bannerAction;

    public MainViewModel(AppServices services)
    {
        _services = services;
        Queue = new QueueViewModel(services, this);
        Export = new ExportViewModel(services, this, () => Queue.Jobs.ToList());
        Presets = new PresetsViewModel(services, this, Queue.ReloadPresets);
        History = new HistoryViewModel(services, this, entry => Queue.RequeueAsync(entry));
        AppSettings = new AppSettingsViewModel(services, this, Queue.NotifyFFmpegChanged, NotifyTraySettingsChanged);

        NavItems =
        [
            new("queue", Loc.T("Kuyruk"), ""),
            new("export", Loc.T("Dışa aktarma"), ""),
            new("presets", Loc.T("Ön ayarlar"), ""),
            new("history", Loc.T("Geçmiş"), ""),
            new("settings", Loc.T("Ayarlar"), "")
        ];
        _selectedNav = NavItems[0];
        _currentPage = Queue;

        Queue.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(QueueViewModel.RunningPill) or nameof(QueueViewModel.OverallProgress) or nameof(QueueViewModel.IsRunning) or nameof(QueueViewModel.IsPaused))
            {
                OnPropertyChanged(nameof(RunningPill));
                OnPropertyChanged(nameof(HasRunningPill));
                OnPropertyChanged(nameof(OverallProgress));
                OnPropertyChanged(nameof(TaskbarState));
            }
            if (e.PropertyName is nameof(QueueViewModel.SummaryText) or nameof(QueueViewModel.RunningPill) or nameof(QueueViewModel.IsPaused))
                OnPropertyChanged(nameof(TrayText));
        };
        Queue.Jobs.CollectionChanged += (_, _) => { OnPropertyChanged(nameof(QueueCount)); OnPropertyChanged(nameof(HasQueue)); };
        Queue.QueueCompleted += OnQueueCompleted;
        services.Watch.FileReady += OnWatchedFile;
        _bannerTimer.Tick += (_, _) => { _bannerTimer.Stop(); BannerText = null; };
    }

    public QueueViewModel Queue { get; }
    public ExportViewModel Export { get; }
    public PresetsViewModel Presets { get; }
    public HistoryViewModel History { get; }
    public AppSettingsViewModel AppSettings { get; }
    public IReadOnlyList<NavItem> NavItems { get; }

    [ObservableProperty] private NavItem? _selectedNav;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(SearchPlaceholder), nameof(GlobalSearch), nameof(CanGoBack))]
    private object _currentPage;
    [ObservableProperty] private string? _bannerText;
    [ObservableProperty] private BannerKind _bannerKind;
    [ObservableProperty] private string? _bannerActionLabel;

    public int QueueCount => Queue.Jobs.Count;
    /// <summary>Gezinme şeridindeki sayı rozeti yalnızca kuyrukta dosya varken görünür.</summary>
    public bool HasQueue => Queue.Jobs.Count > 0;
    public string RunningPill => Queue.RunningPill;
    public bool HasRunningPill => !string.IsNullOrEmpty(Queue.RunningPill);
    public double OverallProgress => Queue.OverallProgress;
    public System.Windows.Shell.TaskbarItemProgressState TaskbarState =>
        !Queue.IsRunning ? System.Windows.Shell.TaskbarItemProgressState.None
        : Queue.IsPaused ? System.Windows.Shell.TaskbarItemProgressState.Paused
        : System.Windows.Shell.TaskbarItemProgressState.Normal;
    public bool CanGoBack => _back.Count > 0 && CurrentPage is SettingsViewModel or PreviewViewModel;

    public string SearchPlaceholder => (CurrentPage as ISearchable)?.SearchPlaceholder ?? Loc.T("Kuyrukta ara");

    /// <summary>Başlık çubuğundaki arama kutusu: açık sayfa aranabilirse ona, değilse kuyruğa gider.</summary>
    public string GlobalSearch
    {
        get => (CurrentPage as ISearchable)?.SearchText ?? Queue.SearchText;
        set
        {
            if (CurrentPage is ISearchable s) s.SearchText = value;
            else
            {
                Navigate(Queue);
                Queue.SearchText = value;
            }
            OnPropertyChanged();
        }
    }

    /// <summary>
    /// Önizleme arka planda kodlama yapıyor olabilir; sayfadan nasıl çıkılırsa çıkılsın (geri, menü, arama) bırakılır.
    /// </summary>
    partial void OnCurrentPageChanged(object? oldValue, object newValue) => (oldValue as PreviewViewModel)?.Cancel();

    partial void OnSelectedNavChanged(NavItem? value)
    {
        if (value is null) return;
        object page = value.Key switch
        {
            "export" => Export,
            "presets" => Presets,
            "history" => History,
            "settings" => AppSettings,
            _ => Queue
        };
        _back.Clear();
        if (page == Export) Export.RefreshPreview();
        if (page == History) History.Refresh();
        // Dışa aktarma ayarları değişmiş olabilir: yan paneldeki "çıktının gideceği yer" yeniden hesaplanır.
        if (page == Queue) Queue.SelectedJob?.Refresh();
        CurrentPage = page;
    }

    private static string? KeyOf(object page) => page switch
    {
        QueueViewModel => "queue",
        ExportViewModel => "export",
        PresetsViewModel => "presets",
        HistoryViewModel => "history",
        AppSettingsViewModel => "settings",
        _ => null
    };

    public void Navigate(object page)
    {
        if (ReferenceEquals(page, CurrentPage)) return;
        if (KeyOf(page) is { } key)
        {
            SelectedNav = NavItems.First(n => n.Key == key);
            if (!ReferenceEquals(CurrentPage, page)) CurrentPage = page;
            return;
        }
        // Menüde olmayan alt sayfa (Tüm ayarlar): menü seçimini kaldır ki menüye tıklayınca geri dönülebilsin
        _back.Push(CurrentPage);
        CurrentPage = page;
        SelectedNav = null;
        OnPropertyChanged(nameof(CanGoBack));
    }

    [RelayCommand]
    public void GoBack()
    {
        var target = _back.Count > 0 ? _back.Pop() : Queue;
        foreach (var j in Queue.Jobs) j.Refresh();
        Queue.ReloadPresets();
        if (KeyOf(target) is { } key) SelectedNav = NavItems.First(n => n.Key == key);
        CurrentPage = target;
        OnPropertyChanged(nameof(CanGoBack));
    }

    public void ShowBanner(string message, BannerKind kind = BannerKind.Info, string? actionLabel = null, Action? action = null)
    {
        BannerText = message;
        BannerKind = kind;
        BannerActionLabel = actionLabel;
        _bannerAction = action;
        _bannerTimer.Stop();
        if (action is null) _bannerTimer.Start();
    }

    [RelayCommand]
    private void BannerAction()
    {
        _bannerAction?.Invoke();
        BannerText = null;
    }

    [RelayCommand] private void CloseBanner() => BannerText = null;

    private void OnQueueCompleted(BatchSummary s)
    {
        Application.Current.Dispatcher.BeginInvoke(() =>
        {
            var o = _services.Settings.Batch;
            var saved = s.InputBytes - s.OutputBytes;
            var result = Loc.T("{0} başarılı", s.Completed) +
                         (s.Failed > 0 ? Loc.T(", {0} sorunlu", s.Failed) : "") +
                         (s.Skipped > 0 ? Loc.T(", {0} atlandı", s.Skipped) : "") +
                         (saved > 0 ? Loc.T(" · {0} yer kazanıldı", Format.Bytes(saved)) : "") +
                         $" · {Format.Duration(s.Elapsed)}";
            ShowBanner(Loc.T("Kuyruk bitti: ") + result, s.Failed > 0 ? BannerKind.Warning : BannerKind.Success);

            if (o.Notify)
            {
                SystemSounds.Asterisk.Play();
                if (Application.Current.MainWindow is { } w) WindowHelper.Flash(w);
                // Pencere önde değilse (ya da tepsideyse) Windows bildirimi olarak da gösterilir; karar tepsi simgesinindir.
                ToastRequested?.Invoke(new TrayToast(Loc.T("Kuyruk bitti"), result, s.Failed > 0));
            }
            if (o.OpenOutputFolder && Queue.Jobs.Select(j => j.Job.OutputPath).LastOrDefault(p => p is not null && File.Exists(p)) is { } last)
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{last}\"") { UseShellExecute = true });

            switch (o.Power)
            {
                case PowerAction.Shutdown:
                    Process.Start(new ProcessStartInfo("shutdown", "/s /t 60") { CreateNoWindow = true, UseShellExecute = false });
                    ShowBanner(Loc.T("Bilgisayar 60 saniye içinde kapanacak."), BannerKind.Warning, Loc.T("Vazgeç"),
                        () => Process.Start(new ProcessStartInfo("shutdown", "/a") { CreateNoWindow = true, UseShellExecute = false }));
                    break;
                case PowerAction.Sleep:
                    WindowHelper.Sleep();
                    break;
            }
        });
    }

    // ------------------------------------------------------------ sistem tepsisi

    /// <summary>Tepsi simgesi bir Windows bildirimi göstersin (pencere önde değilse).</summary>
    public event Action<TrayToast>? ToastRequested;

    /// <summary>Tepsi ayarlarından biri değişti; simge görünürlüğünü buna göre günceller.</summary>
    public event Action? TraySettingsChanged;

    public bool TrayEnabled => _services.Settings.TrayIcon;
    public bool MinimizeToTray => _services.Settings.TrayIcon && _services.Settings.MinimizeToTray;
    public bool CloseToTray => _services.Settings.TrayIcon && _services.Settings.CloseToTray;

    public void NotifyTraySettingsChanged() => TraySettingsChanged?.Invoke();

    /// <summary>Simgenin üstüne gelince görünen metin: çalışırken ilerleme, boştayken kuyruğun özeti.</summary>
    public string TrayText => "FFmpeg Batch GUI\n" +
        (Queue.IsRunning && Queue.IsPaused ? Loc.T("Duraklatıldı · %{0:0}", Queue.OverallProgress * 100)
            : Queue.IsRunning && Queue.RunningPill.Length > 0 ? Queue.RunningPill + RemainingPart()
            : Queue.SummaryText);

    /// <summary>
    /// Kuyruk özetindeki "yaklaşık 12 dk kaldı" bölümü; süre henüz kestirilemiyorsa boş. Özet metninin içinde arandığı
    /// için " · yaklaşık " çevirisi, " · yaklaşık {0} kaldı" çevirisinin başıyla aynı olmalıdır (testi var).
    /// </summary>
    private string RemainingPart()
    {
        var at = Queue.SummaryText.LastIndexOf(Loc.T(" · yaklaşık "), StringComparison.Ordinal);
        return at < 0 ? "" : Queue.SummaryText[at..];
    }

    /// <summary>
    /// Tepsi simgesine sağ tıklanınca açılan menü; her açılışta o anki duruma göre kurulur.
    /// Pencereyi göstermek ve çıkmak pencerenin işidir, o yüzden dışarıdan verilir.
    /// </summary>
    public IReadOnlyList<TrayMenuItem> TrayMenu(Action showWindow, Action exit)
    {
        var items = new List<TrayMenuItem> { new(Loc.T("Pencereyi göster"), showWindow, Default: true), TrayMenuItem.Separator };
        if (Queue.IsRunning)
        {
            items.Add(new(Queue.IsPaused ? Loc.T("Devam et") : Loc.T("Duraklat"), () => Queue.PauseResumeCommand.Execute(null)));
            items.Add(new(Loc.T("Durdur"), () => Queue.StopCommand.Execute(null)));
        }
        else
        {
            var waiting = Queue.Jobs.Count(j => j.Job.CanStart && j.Job.Media is not null);
            items.Add(new(waiting > 0 ? Loc.T("Kuyruğu başlat ({0} dosya)", waiting) : Loc.T("Kuyruğu başlat"), () => Queue.StartCommand.Execute(null), Enabled: waiting > 0));
        }
        items.Add(TrayMenuItem.Separator);
        items.Add(new(Loc.T("Çıkış"), exit));
        return items;
    }

    /// <summary>Pencere ilk kez tepsiye gizlendiğinde nerede olduğunu söyler; oturum başına bir kez.</summary>
    public void NotifyHiddenToTray()
    {
        if (_hiddenHintShown) return;
        _hiddenHintShown = true;
        ToastRequested?.Invoke(new TrayToast(Loc.T("FFmpeg Batch GUI tepside"),
            Queue.IsRunning ? Loc.T("Dönüştürme arka planda sürüyor. Pencereyi açmak için simgeye tıklayın.") : Loc.T("Pencereyi açmak için simgeye tıklayın."),
            Warning: false, EvenWhenActive: true));
    }

    private bool _hiddenHintShown;

    private void OnWatchedFile(string path, WatchFolderRule rule)
    {
        Application.Current.Dispatcher.BeginInvoke(async () =>
        {
            var preset = _services.Presets.Find(rule.PresetId) ?? _services.Presets.Default(_services.Settings.DefaultPresetId);
            var added = await Queue.AddPathsAsync([path], preset);
            if (added.Count == 0) return;
            ShowBanner(Loc.T("İzlenen klasörden eklendi: {0}", Path.GetFileName(path)));
            // Kuyruk çalışıyorsa dosya zaten ona katıldı. Çalışmıyorsa yalnızca bu dosya başlatılır;
            // kullanıcının henüz hazırladığı diğer dosyalara dokunulmaz.
            if (!Queue.IsRunning) await Queue.StartJobsAsync(added, quiet: true);
        });
    }
}
