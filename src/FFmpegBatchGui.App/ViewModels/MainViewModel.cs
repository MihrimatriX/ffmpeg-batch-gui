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
        AppSettings = new AppSettingsViewModel(services, this, Queue.NotifyFFmpegChanged);

        NavItems =
        [
            new("queue", "Kuyruk", ""),
            new("export", "Dışa aktarma", "", Indented: true),
            new("presets", "Ön ayarlar", ""),
            new("history", "Geçmiş", ""),
            new("settings", "Ayarlar", "")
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
        };
        Queue.Jobs.CollectionChanged += (_, _) => OnPropertyChanged(nameof(QueueCount));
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
    public string RunningPill => Queue.RunningPill;
    public bool HasRunningPill => !string.IsNullOrEmpty(Queue.RunningPill);
    public double OverallProgress => Queue.OverallProgress;
    public System.Windows.Shell.TaskbarItemProgressState TaskbarState =>
        !Queue.IsRunning ? System.Windows.Shell.TaskbarItemProgressState.None
        : Queue.IsPaused ? System.Windows.Shell.TaskbarItemProgressState.Paused
        : System.Windows.Shell.TaskbarItemProgressState.Normal;
    public bool CanGoBack => _back.Count > 0 && CurrentPage is SettingsViewModel or PreviewViewModel;

    public string SearchPlaceholder => (CurrentPage as ISearchable)?.SearchPlaceholder ?? "Kuyrukta ara";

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
            var msg = $"Kuyruk bitti: {s.Completed} başarılı" +
                      (s.Failed > 0 ? $", {s.Failed} sorunlu" : "") +
                      (s.Skipped > 0 ? $", {s.Skipped} atlandı" : "") +
                      (saved > 0 ? $" · {Format.Bytes(saved)} yer kazanıldı" : "") +
                      $" · {Format.Duration(s.Elapsed)}";
            ShowBanner(msg, s.Failed > 0 ? BannerKind.Warning : BannerKind.Success);

            if (o.Notify)
            {
                SystemSounds.Asterisk.Play();
                if (Application.Current.MainWindow is { } w) WindowHelper.Flash(w);
            }
            if (o.OpenOutputFolder && Queue.Jobs.Select(j => j.Job.OutputPath).LastOrDefault(p => p is not null && File.Exists(p)) is { } last)
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{last}\"") { UseShellExecute = true });

            switch (o.Power)
            {
                case PowerAction.Shutdown:
                    Process.Start(new ProcessStartInfo("shutdown", "/s /t 60") { CreateNoWindow = true, UseShellExecute = false });
                    ShowBanner("Bilgisayar 60 saniye içinde kapanacak.", BannerKind.Warning, "Vazgeç",
                        () => Process.Start(new ProcessStartInfo("shutdown", "/a") { CreateNoWindow = true, UseShellExecute = false }));
                    break;
                case PowerAction.Sleep:
                    WindowHelper.Sleep();
                    break;
            }
        });
    }

    private void OnWatchedFile(string path, WatchFolderRule rule)
    {
        Application.Current.Dispatcher.BeginInvoke(async () =>
        {
            var preset = _services.Presets.Find(rule.PresetId) ?? _services.Presets.Default(_services.Settings.DefaultPresetId);
            var added = await Queue.AddPathsAsync([path], preset);
            if (added.Count == 0) return;
            ShowBanner($"İzlenen klasörden eklendi: {Path.GetFileName(path)}");
            // Kuyruk çalışıyorsa dosya zaten ona katıldı. Çalışmıyorsa yalnızca bu dosya başlatılır;
            // kullanıcının henüz hazırladığı diğer dosyalara dokunulmaz.
            if (!Queue.IsRunning) await Queue.StartJobsAsync(added, quiet: true);
        });
    }
}
