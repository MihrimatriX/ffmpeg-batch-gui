using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FFmpegBatchGui.App.Infrastructure;
using FFmpegBatchGui.App.Services;
using FFmpegBatchGui.Core.Models;
using FFmpegBatchGui.Core.Probing;
using FFmpegBatchGui.Core.Queue;
using FFmpegBatchGui.Core.Transcoding;
using Microsoft.Win32;

namespace FFmpegBatchGui.App.ViewModels;

public sealed record QualityLevel(string Name, string Hint, int Value)
{
    public string SizeText { get; init; } = "";
    public string ScaleHint { get; init; } = "";
}

/// <summary>
/// Seçili dosyaların toplamı. Adları <see cref="JobViewModel"/>'dekilerle aynıdır: ayrıntı panelindeki boyut kutusu
/// tek dosyayı da toplamı da aynı şablonla çizer.
/// </summary>
public sealed record SelectionTotals(string DurationText, string SourceSizeText, string EstimatedText, string SizeDeltaText, double SizeRatio)
{
    public bool HasSizeDelta => SizeDeltaText.Length > 0;
    public bool IsEstimateLarger { get; init; }
}

/// <summary>Seçili dosyalardan kaçının hangi ön ayarı kullandığı.</summary>
public sealed record PresetCount(string Name, string CountText);

/// <summary>Kuyruk ekranı: dosya ekleme, analiz, süzme, hızlı ayarlar ve başlat/duraklat/durdur.</summary>
public sealed partial class QueueViewModel : ObservableObject, ISearchable
{
    private readonly AppServices _services;
    private readonly INavigator _nav;
    private readonly SemaphoreSlim _probeGate = new(4);
    private readonly System.Windows.Threading.DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private List<JobViewModel> _selection = [];
    private Task _run = Task.CompletedTask;

    public QueueViewModel(AppServices services, INavigator nav)
    {
        _services = services;
        _nav = nav;
        View = CollectionViewSource.GetDefaultView(Jobs);
        View.Filter = o => o is JobViewModel j && PassesFilter(j);
        Filters =
        [
            new("all", Loc.T("Tümü")), new("run", Loc.T("Dönüştürülüyor")), new("queued", Loc.T("Sırada")),
            new("done", Loc.T("Bitti")), new("err", Loc.T("Sorunlu"))
        ];
        _selectedFilter = Filters[0];
        DetailTabs = [new("summary", Loc.T("Özet")), new("info", Loc.T("Dosya bilgisi")), new("command", Loc.T("FFmpeg komutu")), new("log", Loc.T("Günlük"))];
        _selectedDetailTab = DetailTabs[0];
        _detailsOpen = services.Settings.QueueDetailsOpen;
        DetailsHeight = services.Settings.QueueDetailsHeight;
        Presets = new ObservableCollection<Preset>(services.Presets.All);
        PresetsView = Grouping.ByGroup(Presets);
        Jobs.CollectionChanged += (_, _) =>
        {
            // Motor sıradaki işi seçerken listedeki yeri okur
            for (var i = 0; i < Jobs.Count; i++) Jobs[i].Job.QueuePosition = i;
            UpdateCounts();
            OnPropertyChanged(nameof(IsEmpty));
            OnPropertyChanged(nameof(HasNoMatches));
            NotifySelection();
            ScheduleSave();
        };
        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); TrySaveQueue(); };
        services.Engine.JobFinished += _ => Application.Current?.Dispatcher.BeginInvoke(() => { UpdateCounts(); NotifySelection(); });
        services.EncodersChanged += () => Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            foreach (var j in Jobs) j.Refresh();
            OnPropertyChanged(nameof(HardwareSummary));
            OnPropertyChanged(nameof(FFmpegMissing));
            NotifySelection();
        });

        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        timer.Tick += (_, _) => RefreshTotals();
        timer.Start();
    }

    public ObservableCollection<JobViewModel> Jobs { get; } = [];
    public ICollectionView View { get; }
    public IReadOnlyList<FilterOption> Filters { get; }
    public ObservableCollection<Preset> Presets { get; }
    /// <summary>Ön ayarlar, gruplarına ayrılmış halde (açılır listenin kaynağı).</summary>
    public ICollectionView PresetsView { get; }
    public bool IsEmpty => Jobs.Count == 0;
    public bool HasNoMatches => !IsEmpty && View.IsEmpty;
    public bool HasActiveFilter => SelectedFilter.Key != "all" || !string.IsNullOrWhiteSpace(SearchText);
    public string NoMatchesText => !string.IsNullOrWhiteSpace(SearchText)
        ? Loc.T("“{0}” ile eşleşen dosya yok.", SearchText.Trim())
        : Loc.T("“{0}” süzgecinde dosya yok.", SelectedFilter.Label);
    public bool FFmpegMissing => !_services.Locator.IsAvailable;
    public string HardwareSummary => _services.HardwareSummary;
    public string DefaultPresetName => _services.Presets.Default(_services.Settings.DefaultPresetId).Name;
    public string DestinationSummary
    {
        get
        {
            var o = _services.Settings.Batch;
            return o.Destination switch
            {
                DestinationMode.SingleFolder => string.IsNullOrWhiteSpace(o.OutputRoot) ? Loc.T("Tek bir klasöre") : Path.GetFileName(o.OutputRoot.TrimEnd('\\', '/')) is { Length: > 0 } name ? Loc.T("Tek klasör: {0}", name) : o.OutputRoot,
                DestinationMode.MirrorStructure => Loc.T("Klasör yapısını koru"),
                DestinationMode.ReplaceSource => Loc.T("Orijinalin yerine"),
                _ => string.IsNullOrWhiteSpace(o.BesideSourceFolderName) ? Loc.T("Kaynağın yanına") : Loc.T("Kaynağın yanına ({0})", o.BesideSourceFolderName)
            };
        }
    }

    [ObservableProperty] private FilterOption _selectedFilter;
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private JobViewModel? _selectedJob;
    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private bool _isPaused;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HeaderSubtitle))]
    private string _summaryText = Loc.T("Dosya ekleyerek başlayın.");
    [ObservableProperty] private double _overallProgress;
    [ObservableProperty] private string _runningPill = "";
    [ObservableProperty] private int _gpuParallel;
    [ObservableProperty] private int _cpuParallel;
    [ObservableProperty] private IReadOnlyList<QualityLevel> _qualityLevels = [];
    [ObservableProperty] private QualityLevel? _selectedQuality;
    [ObservableProperty] private bool _hasFinished;
    [ObservableProperty] private bool _hasRetryableFailed;
    [ObservableProperty] private string _retryFailedLabel = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasBatchSizeSummary), nameof(BatchSizeSuffix), nameof(HeaderSubtitle))]
    private string _batchSizeSummary = "";
    public bool HasBatchSizeSummary => !IsRunning && BatchSizeSummary.Length > 0;
    public string BatchSizeSuffix => HasBatchSizeSummary ? " · " + BatchSizeSummary : "";
    public string HeaderSubtitle => SummaryText + BatchSizeSuffix;

    public string SearchPlaceholder => Loc.T("Kuyrukta ara");
    public bool HasSelection => SelectedJob is not null;
    public bool IsMultiSelected => _selection.Count > 1;
    public string SelectionText => _selection.Count > 1 ? Loc.T("{0} dosya seçili", _selection.Count) : Loc.T("Seçili dosya");
    public bool IsSingleSelected => HasSelection && !IsMultiSelected;
    /// <summary>Seçilenlerden en az birinin ayarı değiştirilebilir mi? Dönüştürülmekte olan dosyanınki değiştirilemez.</summary>
    public bool CanEditSelection => Targets.Any(j => j.CanEdit);
    /// <summary>Birden çok satır seçiliyken seçim çubuğunda "birleştir" düğmesi görünür.</summary>
    public bool CanMerge => _selection.Count > 1;
    public string MergeLabel => Loc.T("{0} dosyayı tek dosyada birleştir", _selection.Count);
    public bool IsMergedSelected => !IsMultiSelected && SelectedJob?.Job.IsMerged == true;
    public bool HasActiveSelection => Targets.Any(j => j.Job.IsActive);
    public bool HasStartableSelection => Targets.Any(j => j.Job.Media is not null && !j.Job.IsActive);
    public bool ShowOpenOutputAction => !IsMultiSelected && SelectedJob is { IsCompleted: true };
    public bool ShowResetPreset => Targets.Any(j => j.Job.IsCustomized && j.CanEdit);
    public bool HasMixedPresets => _selection.Count > 1 && _selection.Select(j => j.Job.Preset.Id).Distinct().Count() > 1;
    public string MultiPresetHint => HasMixedPresets
        ? Loc.T("Seçili dosyalarda farklı ön ayarlar var · değişiklik seçili {0} dosyaya uygulanır", _selection.Count)
        : Loc.T("Değişiklik seçili {0} dosyaya uygulanır", _selection.Count);
    /// <summary>Ön ayar kutusunun ipucu: tek dosyada ön ayarın ne yaptığı, çoklu seçimde değişikliğin kaç dosyaya uygulanacağı.</summary>
    public string? PresetHint => IsMultiSelected ? MultiPresetHint : SelectedJob?.Job.Preset.Description;
    /// <summary>Çoklu seçimde çubuğun ikinci satırı: geniş pencerede boyut ve süre, darda yalnızca <see cref="MultiSelectionSize"/>.</summary>
    public string MultiSelectionDetail => _selection.Count < 2 ? ""
        : string.Join(" · ", new[] { MultiSelectionSize, SelectionTotals.DurationText }.Where(part => part.Length > 0));
    public string MultiSelectionSize
    {
        get
        {
            if (_selection.Count < 2) return "";
            var total = SelectionTotals;
            return total.HasSizeDelta ? $"{total.SourceSizeText} → {total.EstimatedText} ({total.SizeDeltaText})" : total.SourceSizeText;
        }
    }

    // ------------------------------------------------------------ ayrıntı paneli: seçim çubuğunun üstünde açılır

    public IReadOnlyList<PageTab> DetailTabs { get; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(DetailView), nameof(CanOpenDetailPage))]
    private PageTab _selectedDetailTab;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(DetailView), nameof(DetailsToggleText))]
    private bool _detailsOpen;
    /// <summary>Kullanıcının istediği yükseklik. Pencere alçaksa görünüm daha azını verir, pencere büyüyünce buna döner.</summary>
    public double DetailsHeight { get; set; }
    public string DetailsToggleText => DetailsOpen ? Loc.T("Ayrıntıları gizle") : Loc.T("Ayrıntıları göster");
    /// <summary>
    /// Panelde çizilecek bölüm. Panel kapalıyken hiçbiri çizilmez; canlı akan günlük boşuna bir metin kutusuna yazılmaz.
    /// </summary>
    public string DetailView => !DetailsOpen ? "closed" : IsMultiSelected ? "multi" : HasSelection ? SelectedDetailTab.Key : "none";
    /// <summary>Dosya bilgisi ve günlük, dosyanın kendi sayfasında daha geniş açılabilir.</summary>
    public bool CanOpenDetailPage => IsSingleSelected && SelectedDetailTab.Key is "info" or "log";

    public SelectionTotals SelectionTotals
    {
        get
        {
            var duration = TimeSpan.FromSeconds(_selection.Sum(j => j.Job.Media?.Duration.TotalSeconds ?? 0));
            var src = _selection.Sum(j => j.SourceBytes);
            var est = _selection.Sum(j => j.EstimatedBytes);
            var known = src > 0 && est > 0;
            var change = known ? (est / (double)src - 1) * 100 : 0;
            return new SelectionTotals(
                duration > TimeSpan.Zero ? Format.Duration(duration) : "",
                src > 0 ? Format.Bytes(src) : "",
                known ? "≈ " + Format.Bytes(est) : "—",
                known ? $"{(change <= 0 ? "−" : "+")}{Math.Abs(change):0}%" : "",
                known ? Math.Clamp(est / (double)src, 0.02, 1) : 0) { IsEstimateLarger = change > 0 };
        }
    }

    public IReadOnlyList<PresetCount> SelectionPresets => _selection
        .GroupBy(j => j.PresetName)
        .OrderByDescending(g => g.Count())
        .Select(g => new PresetCount(g.Key, Loc.T("{0} dosya", g.Count())))
        .ToList();

    partial void OnDetailsOpenChanged(bool value)
    {
        _services.Settings.QueueDetailsOpen = value;
        _services.SaveSettings();
    }

    /// <summary>Panelin kenarı bırakılınca çağrılır; sürüklerken her adımda diske yazılmaz.</summary>
    public void SaveDetailsHeight()
    {
        _services.Settings.QueueDetailsHeight = DetailsHeight;
        _services.SaveSettings();
    }

    [RelayCommand] private void ToggleDetails() => DetailsOpen = !DetailsOpen;

    /// <summary>Paneldeki sekmeyi dosyanın sayfasında açar.</summary>
    [RelayCommand]
    private void OpenDetailPage()
    {
        if (SelectedJob is { } vm) OpenSettingsFor(vm, SelectedDetailTab.Key is "info" or "log" ? SelectedDetailTab.Key : "settings");
    }

    [RelayCommand]
    private void CopyDetails()
    {
        if (SelectedJob is { } vm) _nav.Copy(vm.DetailsText, Loc.T("Dosya bilgisi panoya kopyalandı."));
    }

    [RelayCommand]
    private void CopyLog()
    {
        if (SelectedJob is { } vm) _nav.Copy(vm.LogText, Loc.T("Günlük panoya kopyalandı."));
    }

    public event Action<BatchSummary>? QueueCompleted;
    /// <summary>Satırlar taşındıktan sonra görünümün çoklu seçimi geri kurması için.</summary>
    public event Action<IReadOnlyList<JobViewModel>>? ReselectRequested;

    partial void OnSelectedFilterChanged(FilterOption value)
    {
        View.Refresh();
        OnPropertyChanged(nameof(HasNoMatches));
        OnPropertyChanged(nameof(HasActiveFilter));
        OnPropertyChanged(nameof(NoMatchesText));
    }

    partial void OnSearchTextChanged(string value)
    {
        View.Refresh();
        OnPropertyChanged(nameof(HasNoMatches));
        OnPropertyChanged(nameof(HasActiveFilter));
        OnPropertyChanged(nameof(NoMatchesText));
        _nav.SyncSearch();
    }

    partial void OnIsRunningChanged(bool value)
    {
        OnPropertyChanged(nameof(HasBatchSizeSummary));
        OnPropertyChanged(nameof(BatchSizeSuffix));
        OnPropertyChanged(nameof(HeaderSubtitle));
        NotifySelection();
        WindowHelper.KeepAwake(IsRunning && !IsPaused);
    }

    partial void OnIsPausedChanged(bool value) => WindowHelper.KeepAwake(IsRunning && !IsPaused);

    partial void OnSelectedJobChanged(JobViewModel? value)
    {
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(SelectedPreset));
        OnPropertyChanged(nameof(IsMergedSelected));
        NotifySelection();
        BuildQualityLevels();
    }

    public void SetSelection(IEnumerable<JobViewModel> selection)
    {
        var mixed = HasMixedPresets;
        _selection = selection.ToList();
        NotifySelection();
        // Kalite basamakları tek bir codec'e göredir: ön ayarlar karışınca gizlenir, yeniden aynı olunca kurulur.
        if (mixed != HasMixedPresets) BuildQualityLevels();
    }

    public void RefreshAfterReturn()
    {
        SelectedJob?.Refresh();
        OnPropertyChanged(nameof(DefaultPresetName));
        OnPropertyChanged(nameof(DestinationSummary));
        NotifySelection();
        BuildQualityLevels();
        RefreshTotals();
    }

    private void NotifySelection()
    {
        OnPropertyChanged(nameof(SelectionText));
        OnPropertyChanged(nameof(IsMultiSelected));
        OnPropertyChanged(nameof(IsMergedSelected));
        OnPropertyChanged(nameof(CanMerge));
        OnPropertyChanged(nameof(MergeLabel));
        OnPropertyChanged(nameof(HasActiveSelection));
        OnPropertyChanged(nameof(HasStartableSelection));
        OnPropertyChanged(nameof(ShowOpenOutputAction));
        OnPropertyChanged(nameof(ShowResetPreset));
        OnPropertyChanged(nameof(HasMixedPresets));
        OnPropertyChanged(nameof(MultiPresetHint));
        OnPropertyChanged(nameof(PresetHint));
        OnPropertyChanged(nameof(MultiSelectionDetail));
        OnPropertyChanged(nameof(MultiSelectionSize));
        OnPropertyChanged(nameof(IsSingleSelected));
        OnPropertyChanged(nameof(CanEditSelection));
        OnPropertyChanged(nameof(SelectedPreset));
        OnPropertyChanged(nameof(DetailView));
        OnPropertyChanged(nameof(CanOpenDetailPage));
        OnPropertyChanged(nameof(SelectionTotals));
        OnPropertyChanged(nameof(SelectionPresets));
    }

    private IEnumerable<JobViewModel> Targets => _selection.Count > 0 ? _selection : SelectedJob is null ? [] : [SelectedJob];

    private bool PassesFilter(JobViewModel j)
    {
        if (!string.IsNullOrWhiteSpace(SearchText))
        {
            var q = SearchText.Trim();
            if (!j.FileName.Contains(q, StringComparison.CurrentCultureIgnoreCase) &&
                !j.PresetName.Contains(q, StringComparison.CurrentCultureIgnoreCase) &&
                !j.SourcePath.Contains(q, StringComparison.CurrentCultureIgnoreCase))
                return false;
        }
        return SelectedFilter.Key switch
        {
            "run" => j.Job.Status is JobStatus.Running or JobStatus.Paused,
            "queued" => j.Job.Status is JobStatus.Queued or JobStatus.Ready or JobStatus.Analyzing,
            "done" => j.Job.Status == JobStatus.Completed,
            "err" => j.Job.Status is JobStatus.Failed or JobStatus.Skipped or JobStatus.Canceled,
            _ => true
        };
    }

    private int _statusSignature;

    private void UpdateCounts()
    {
        foreach (var f in Filters) f.Count = Jobs.Count(j => f.Key == "all" || PassesFilterKey(j, f.Key));
        HasFinished = Jobs.Any(j => j.Job.Status is JobStatus.Completed or JobStatus.Skipped);
        var failedCount = Jobs.Count(j => j.Job.Status == JobStatus.Failed && j.Job.Media is not null);
        HasRetryableFailed = failedCount > 0;
        RetryFailedLabel = failedCount == 1 ? Loc.T("Sorunluyu yeniden dene") : Loc.T("Sorunluları yeniden dene ({0})", failedCount);
        // Görünümü yalnızca süzgeç sonucu değişebilecekse yenile (sürekli yenileme çoklu seçimi bozar)
        var signature = HashCode.Combine(Jobs.Count, string.Join(',', Jobs.Select(j => (int)j.Job.Status)));
        if (signature != _statusSignature)
        {
            if (SelectedFilter.Key != "all" || !string.IsNullOrWhiteSpace(SearchText)) View.Refresh();
            NotifySelection();   // seçili dosya başladıysa çubukta "Şimdi dönüştür" yerine "Durdur" görünür
        }
        _statusSignature = signature;
        OnPropertyChanged(nameof(HasNoMatches));
    }

    private static bool PassesFilterKey(JobViewModel j, string key) => key switch
    {
        "run" => j.Job.Status is JobStatus.Running or JobStatus.Paused,
        "queued" => j.Job.Status is JobStatus.Queued or JobStatus.Ready or JobStatus.Analyzing,
        "done" => j.Job.Status == JobStatus.Completed,
        "err" => j.Job.Status is JobStatus.Failed or JobStatus.Skipped or JobStatus.Canceled,
        _ => true
    };

    private void RefreshTotals()
    {
        var active = Jobs.Where(j => j.Job.Status is JobStatus.Running or JobStatus.Paused or JobStatus.Queued).ToList();
        var running = Jobs.Count(j => j.Job.Status == JobStatus.Running);
        var pending = Jobs.Count(j => j.Job.CanStart);

        if (IsRunning && active.Count > 0)
        {
            // Bu turda biten işler de hesaptadır; yalnızca kalanlara bakılsa her dosya bitince yüzde geri düşerdi.
            var finished = _services.Engine.Session.Where(j => j.IsFinished).Sum(j => j.Media?.Duration.TotalSeconds ?? 0);
            var totalSec = finished + active.Sum(j => j.Job.Media?.Duration.TotalSeconds ?? 0);
            var doneSec = finished + active.Sum(j => (j.Job.Media?.Duration.TotalSeconds ?? 0) * j.Job.Progress);
            OverallProgress = totalSec > 0 ? doneSec / totalSec : 0;
            var speed = active.Where(j => j.Job.Speed > 0).Sum(j => j.Job.Speed);
            var remaining = speed > 0 ? TimeSpan.FromSeconds((totalSec - doneSec) / speed) : (TimeSpan?)null;
            SummaryText = Loc.T("{0} dosya · {1} tanesi aynı anda dönüştürülüyor", Jobs.Count, running) + (remaining is { } r ? Loc.T(" · yaklaşık {0} kaldı", Format.Duration(r)) : "");
            RunningPill = IsPaused ? Loc.T("Duraklatıldı") : Loc.T("{0} iş sürüyor · %{1:0}", running, OverallProgress * 100);
            BatchSizeSummary = "";
        }
        else
        {
            OverallProgress = 0;
            RunningPill = "";
            var done = Jobs.Count(j => j.Job.Status == JobStatus.Completed);
            SummaryText = Jobs.Count == 0
                ? Loc.T("Dosya ekleyerek başlayın.")
                : Loc.T("{0} dosya · {1} tanesi başlatılmayı bekliyor", Jobs.Count, pending) + (done > 0 ? Loc.T(" · {0} tanesi bitti", done) : "");

            var readyWithMedia = Jobs.Where(j => j.Job.CanStart && j.Job.Media is not null).ToList();
            var srcBytes = readyWithMedia.Sum(j => j.SourceBytes);
            var estBytes = readyWithMedia.Sum(j => j.EstimatedBytes);
            if (srcBytes > 0 && estBytes > 0)
            {
                var change = (estBytes / (double)srcBytes - 1) * 100;
                BatchSizeSummary = $"{Format.Bytes(srcBytes)} → ≈ {Format.Bytes(estBytes)} ({(change <= 0 ? "−" : "+")}{Math.Abs(change):0}%)";
            }
            else BatchSizeSummary = "";
        }
        OnPropertyChanged(nameof(HasBatchSizeSummary));
        UpdateCounts();
    }

    // ------------------------------------------------------------ ekleme

    [RelayCommand]
    private async Task AddFiles()
    {
        var dlg = new OpenFileDialog
        {
            Multiselect = true,
            Title = Loc.T("Dönüştürülecek dosyaları seçin"),
            Filter = Loc.T("Video ve ses|") + string.Join(';', MediaProbe.MediaExtensions.Select(e => "*" + e)) + Loc.T("|Tüm dosyalar|*.*")
        };
        if (dlg.ShowDialog() == true) await AddPathsAsync(dlg.FileNames);
    }

    [RelayCommand]
    private async Task AddFolder()
    {
        var dlg = new OpenFolderDialog { Title = Loc.T("Klasör seçin (alt klasörler de taranır)"), Multiselect = true };
        if (dlg.ShowDialog() == true) await AddPathsAsync(dlg.FolderNames);
    }

    /// <summary>
    /// Dosya ve klasörleri kuyruğa ekler, analiz eder. Kuyruk o sırada çalışıyorsa eklenenler beklemeden
    /// çalışan tura katılır. Eklenen satırları döndürür. Klasörlerde uygulamanın kendi çıktıları ve sakladığı
    /// orijinaller atlanır (<see cref="FolderScan"/>); tek tek seçilen dosyalar her zaman eklenir.
    /// </summary>
    /// <param name="outputFolder">Doluysa bu dosyaların çıktısı dışa aktarma ayarı yerine bu klasöre yazılır.</param>
    /// <param name="prepare">Yeni işin ayarlarını değiştirir. Analizden önce çağrılır: çalışan kuyruk işi hemen alabilir.</param>
    public async Task<IReadOnlyList<JobViewModel>> AddPathsAsync(IEnumerable<string> paths, Preset? preset = null, string? outputFolder = null, Action<ConversionJob>? prepare = null)
    {
        var input = paths.ToList();
        var options = _services.Settings.Batch;

        // Büyük ya da ağ üzerindeki klasörlerde tarama uzun sürer; arayüz donmasın.
        var (found, own) = await Task.Run(() =>
        {
            List<(string File, string? Root)> list = [], ours = [];
            foreach (var path in input)
            {
                if (Directory.Exists(path))
                {
                    var scan = FolderScan.Scan(path, options, _services.Engine.IsOwnFile);
                    list.AddRange(scan.Files.Select(f => (f, (string?)path)));
                    ours.AddRange(scan.Own.Select(f => (f, (string?)path)));
                }
                else if (File.Exists(path) && MediaProbe.IsMediaFile(path)) list.Add((path, null));
            }
            return (list, ours);
        });
        if (input.Count == 0) return [];
        return await AddFoundAsync(found, own, preset ?? _services.Presets.Default(_services.Settings.DefaultPresetId), outputFolder, prepare);
    }

    /// <param name="own">Klasörde bulunup eklenmeyen, uygulamanın kendi dosyaları; kullanıcı isterse eklenirler.</param>
    private async Task<IReadOnlyList<JobViewModel>> AddFoundAsync(IReadOnlyList<(string File, string? Root)> found, IReadOnlyList<(string File, string? Root)> own,
        Preset preset, string? outputFolder, Action<ConversionJob>? prepare)
    {
        var existing = new HashSet<string>(Jobs.Select(j => j.SourcePath), StringComparer.OrdinalIgnoreCase);
        var added = new List<JobViewModel>();
        foreach (var (file, root) in found)
        {
            if (!existing.Add(file)) continue;
            var job = new ConversionJob(file, preset, root) { OutputFolder = outputFolder };
            prepare?.Invoke(job);
            added.Add(Add(job));
        }

        // Kuyrukta zaten duranlar (ör. az önce elle eklenenler) "eklenmedi" diye söylenmez.
        var leftOut = own.Where(o => !existing.Contains(o.File)).ToList();
        void TellLeftOut() => _nav.ShowBanner(
            Loc.T("Klasördeki {0} dosya eklenmedi: uygulamanın çıktıları ya da sakladığı orijinaller.", leftOut.Count), BannerKind.Info,
            Loc.T("Yine de ekle"), () => _ = AddFoundAsync(leftOut, [], preset, outputFolder, prepare));

        if (added.Count == 0)
        {
            if (leftOut.Count > 0) TellLeftOut();
            else _nav.ShowBanner(found.Count > 0 ? Loc.T("Bu dosyalar zaten kuyrukta.") : Loc.T("Eklenebilecek video ya da ses dosyası bulunamadı."), BannerKind.Info);
            return added;
        }
        SelectedJob ??= added[0];
        if (leftOut.Count > 0) TellLeftOut();
        if (FFmpegMissing) return added;
        await Task.WhenAll(added.Select(AnalyzeAsync));

        if (IsRunning)
        {
            var ready = added.Where(j => j.Job.CanStart && j.Job.Media is not null).ToList();
            if (ready.Count > 0)
            {
                if (leftOut.Count == 0) _nav.ShowBanner(ready.Count == 1 ? Loc.T("Dosya çalışan kuyruğa eklendi.") : Loc.T("{0} dosya çalışan kuyruğa eklendi.", ready.Count), BannerKind.Info);
                _ = StartJobsAsync(ready, quiet: true);
            }
        }
        return added;
    }

    /// <summary>
    /// Bu dosyanın bitmiş satırını listeden kaldırır (Geçmiş'te durur). İzlenen klasöre aynı adla yeni bir kayıt
    /// düştüğünde eski satır yüzünden "zaten kuyrukta" sayılmasın diye.
    /// </summary>
    public void ForgetFinished(string path)
    {
        foreach (var j in Jobs.Where(j => j.Job.IsFinished && !j.Job.IsMerged && string.Equals(j.SourcePath, path, StringComparison.OrdinalIgnoreCase)).ToList())
            Jobs.Remove(j);
    }

    private JobViewModel Add(ConversionJob job)
    {
        var vm = new JobViewModel(job, _services);
        Jobs.Add(vm);
        return vm;
    }

    private async Task AnalyzeAsync(JobViewModel vm)
    {
        await _probeGate.WaitAsync();
        try
        {
            var media = await Task.Run(async () =>
            {
                if (!vm.Job.IsMerged) return await _services.Probe.ProbeAsync(vm.SourcePath, CancellationToken.None);
                // Birleştirilmiş iş (geri yüklenen kuyruk, geçmişten yeniden ekleme): her parça okunur, plan yeniden kurulur.
                var parts = new List<MediaInfo>();
                foreach (var part in vm.Job.Parts) parts.Add(await _services.Probe.ProbeAsync(part, CancellationToken.None));
                return MergePlan.Combine(parts);
            });
            vm.Job.Media = media;
            vm.Job.Status = JobStatus.Ready;
            vm.Job.ThumbnailPath = await Task.Run(() => _services.Probe.CreateThumbnailAsync(media, _services.Store.ThumbnailCache, CancellationToken.None));
        }
        catch (Exception ex)
        {
            vm.Job.Status = JobStatus.Failed;
            vm.Job.Error = Loc.T("Dosya okunamadı: ") + ex.Message.Split('\n')[0];
            vm.Job.SuggestedFix = Loc.T("Dosya bozuk olabilir ya da desteklenmeyen bir türde.");
        }
        finally
        {
            _probeGate.Release();
            if (ReferenceEquals(vm, SelectedJob)) BuildQualityLevels();
            UpdateCounts();
        }
    }

    // ------------------------------------------------------------ birleştirme

    /// <summary>
    /// Seçili satırları, listedeki sıralarıyla tek bir işte birleştirir. Ayarlar ilk satırdan alınır.
    /// Zaten birleştirilmiş bir satır seçildiyse parçaları yeni işe katılır.
    /// </summary>
    [RelayCommand]
    private void MergeSelected()
    {
        var rows = Targets.Where(Jobs.Contains).OrderBy(j => Jobs.IndexOf(j)).ToList();
        if (rows.Count < 2)
        {
            _nav.ShowBanner(Loc.T("Birleştirmek için en az iki dosya seçin (Ctrl ya da Shift ile tıklayarak)."), BannerKind.Info);
            return;
        }
        if (rows.Any(r => r.Job.IsActive))
        {
            _nav.ShowBanner(Loc.T("Sırada bekleyen ya da dönüştürülen dosyalar birleştirilemez. Önce durdurun."), BannerKind.Info);
            return;
        }
        if (rows.Any(r => r.Job.Media is null))
        {
            _nav.ShowBanner(Loc.T("Seçili dosyalardan bazıları okunamadı ya da hâlâ analiz ediliyor; onlar olmadan yeniden deneyin."), BannerKind.Info);
            return;
        }

        var parts = rows.SelectMany(r => r.Job.Media!.IsMerged ? r.Job.Media.Parts : [r.Job.Media]).ToList();
        MediaInfo merged;
        try { merged = MergePlan.Combine(parts); }
        catch (InvalidOperationException ex)
        {
            _nav.ShowBanner(ex.Message, BannerKind.Warning);
            return;
        }

        var first = rows[0].Job;
        var job = new ConversionJob(parts.Select(p => p.Path).ToList(), first.Preset)
        {
            Settings = first.Settings.Clone(),
            IsCustomized = first.IsCustomized,
            Media = merged,
            ThumbnailPath = first.ThumbnailPath,
            Status = JobStatus.Ready
        };
        var index = Jobs.IndexOf(rows[0]);
        foreach (var r in rows) Jobs.Remove(r);
        var vm = new JobViewModel(job, _services);
        Jobs.Insert(Math.Clamp(index, 0, Jobs.Count), vm);
        Select([vm]);

        _nav.ShowBanner(merged.Merge == MergeMode.Demuxer
            ? Loc.T("{0} dosya tek işte birleştirildi. Aynı biçimdeler: “Yalnızca kapsayıcı değiştir” ön ayarıyla yeniden kodlamadan eklenebilirler.", parts.Count)
            : Loc.T("{0} dosya tek işte birleştirildi. Biçimleri farklı ({1}); ilk dosyanın boyutuna getirilip yeniden kodlanacaklar.", parts.Count, merged.MergeDifference),
            BannerKind.Success);
    }

    /// <summary>Birleştirilmiş işi yeniden ayrı satırlara böler; her satır işin o andaki ayarlarını alır.</summary>
    [RelayCommand]
    private void SplitSelected()
    {
        var rows = Targets.Where(j => Jobs.Contains(j) && j.Job.IsMerged).ToList();
        if (rows.Count == 0)
        {
            _nav.ShowBanner(Loc.T("Seçili satır birleştirilmiş bir iş değil."), BannerKind.Info);
            return;
        }
        if (rows.Any(r => r.Job.IsActive))
        {
            _nav.ShowBanner(Loc.T("Sırada bekleyen ya da dönüştürülen iş ayrılamaz. Önce durdurun."), BannerKind.Info);
            return;
        }

        var added = new List<JobViewModel>();
        foreach (var row in rows)
        {
            var index = Jobs.IndexOf(row);
            Jobs.Remove(row);
            for (var i = 0; i < row.Job.Parts.Count; i++)
            {
                var job = new ConversionJob(row.Job.Parts[i], row.Job.Preset) { Settings = row.Job.Settings.Clone(), IsCustomized = row.Job.IsCustomized };
                var vm = new JobViewModel(job, _services);
                Jobs.Insert(Math.Clamp(index + i, 0, Jobs.Count), vm);
                added.Add(vm);
                // Parçanın analizi eldeyse yeniden okumaya gerek yok; yalnızca küçük resmi üretilir.
                if (row.Job.Media?.Parts.ElementAtOrDefault(i) is { } known)
                {
                    job.Media = known;
                    job.Status = JobStatus.Ready;
                    if (i == 0) job.ThumbnailPath = row.Job.ThumbnailPath;
                    else _ = CreateThumbnailAsync(vm, known);
                }
                else if (!FFmpegMissing) _ = AnalyzeAsync(vm);
            }
        }
        Select(added);
    }

    private async Task CreateThumbnailAsync(JobViewModel vm, MediaInfo media)
    {
        try { vm.Job.ThumbnailPath = await Task.Run(() => _services.Probe.CreateThumbnailAsync(media, _services.Store.ThumbnailCache, CancellationToken.None)); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception) { /* küçük resim süs; yokluğu işi engellemez */ }
    }

    /// <summary>Seçimi verilen satırlara taşır ve görünümün (çoklu seçim dahil) buna uymasını ister.</summary>
    private void Select(IReadOnlyList<JobViewModel> rows)
    {
        _selection = rows.ToList();
        SelectedJob = rows.Count > 0 ? rows[0] : Jobs.FirstOrDefault();
        ReselectRequested?.Invoke(rows);
        NotifySelection();
        OnPropertyChanged(nameof(IsMergedSelected));
    }

    /// <summary>Birden çok dosyayı baştan birleştirilmiş tek bir iş olarak ekler (geçmişten yeniden ekleme).</summary>
    public async Task<JobViewModel?> AddMergedAsync(IReadOnlyList<string> parts, Preset? preset = null, Action<ConversionJob>? prepare = null)
    {
        if (parts.FirstOrDefault(p => !File.Exists(p)) is { } missing)
        {
            _nav.ShowBanner(Loc.T("Birleştirilecek dosya artık yerinde değil: ") + Path.GetFileName(missing), BannerKind.Warning);
            return null;
        }
        var job = new ConversionJob(parts, preset ?? _services.Presets.Default(_services.Settings.DefaultPresetId));
        prepare?.Invoke(job);
        var vm = Add(job);
        SelectedJob ??= vm;
        if (!FFmpegMissing) await AnalyzeAsync(vm);
        return vm;
    }

    /// <summary>
    /// Geçmişteki bir işi, o zamanki ön ayarı ve dosyaya özel ayarlarıyla yeniden kuyruğa ekler; birleştirilmiş iş bütün
    /// parçalarıyla geri gelir. Ön ayar silinmişse varsayılan kullanılır.
    /// </summary>
    /// <returns>Eklendi mi? Eklenmediyse nedeni bildirilmiştir.</returns>
    public async Task<bool> RequeueAsync(HistoryEntry entry)
    {
        var preset = _services.Presets.Find(entry.PresetId);
        if (entry.Parts is { Count: > 1 } parts) return await AddMergedAsync(parts, preset, Prepare) is not null;
        ForgetFinished(entry.SourcePath);   // bitmiş satırı hâlâ listedeyse "zaten kuyrukta" sayılmasın
        return (await AddPathsAsync([entry.SourcePath], preset, prepare: Prepare)).Count > 0;

        void Prepare(ConversionJob job)
        {
            if (entry.Settings is { } settings)
            {
                job.Settings = settings.Clone();
                job.IsCustomized = true;
            }
            job.IgnoreEarlierAttempt = entry.Status == JobStatus.Skipped;
        }
    }

    // ------------------------------------------------------------ hızlı ayarlar

    /// <summary>Seçilenlerin ortak ön ayarı; ön ayarları farklıysa null (kutuda "Farklı ön ayarlar" yazar).</summary>
    public Preset? SelectedPreset
    {
        get => HasMixedPresets ? null : SelectedJob?.Job.Preset;
        set
        {
            if (value is null) return;
            var targets = Targets.ToList();
            if (targets.Count == 0) return;
            if (targets.All(j => ReferenceEquals(value, j.Job.Preset) && !j.Job.IsCustomized)) return;
            var blocked = 0;
            foreach (var j in targets)
            {
                if (!j.CanEdit) { blocked++; continue; }
                j.MarkEdited();
                j.Job.ApplyPreset(value, keepTrim: true);
                j.Refresh();
            }
            if (blocked > 0) _nav.ShowBanner(Loc.T("Dönüştürülmekte olan dosyanın ön ayarı değiştirilemez."), BannerKind.Info);
            OnPropertyChanged();
            NotifySelection();
            BuildQualityLevels();
            RefreshTotals();
            ScheduleSave();
        }
    }

    /// <summary>Seçili dosyalardaki özel ayarları kaldırır ve seçili ön ayarın temiz haline döndürür.</summary>
    [RelayCommand]
    private void ResetToPreset()
    {
        var edited = Targets.Where(j => j.Job.IsCustomized && j.CanEdit).ToList();
        if (edited.Count == 0) return;
        foreach (var j in edited)
        {
            j.Job.ApplyPreset(j.Job.Preset);
            j.Refresh();
        }
        NotifySelection();
        BuildQualityLevels();
        RefreshTotals();
        ScheduleSave();
        _nav.ShowBanner(edited.Count == 1
            ? Loc.T("“{0}” ön ayarına sıfırlandı.", edited[0].Job.Preset.Name)
            : Loc.T("{0} dosya ön ayarına sıfırlandı.", edited.Count), BannerKind.Info);
    }

    /// <summary>Ön ayarlar sayfasından: bekleyen tüm dosyalara bu ön ayarı uygular.</summary>
    public int ApplyPresetToPending(Preset preset)
    {
        var count = 0;
        foreach (var j in Jobs.Where(j => j.CanEdit && !j.Job.IsFinished))
        {
            j.Job.ApplyPreset(preset, keepTrim: true);
            j.Refresh();
            count++;
        }
        if (count > 0)
        {
            OnPropertyChanged(nameof(SelectedPreset));
            NotifySelection();
            BuildQualityLevels();
            RefreshTotals();
            ScheduleSave();
        }
        return count;
    }

    private static (string Name, string Hint)[] LevelNames =>
        [(Loc.T("Küçük dosya"), Loc.T("paylaşmak için")), (Loc.T("Dengeli"), Loc.T("önerilen")), (Loc.T("Yüksek"), Loc.T("kurgu ve arşiv")), (Loc.T("En yüksek"), Loc.T("gözle fark edilmez"))];

    private static int[] QualityScale(VideoCodec c) => c switch
    {
        VideoCodec.Hevc => [30, 26, 22, 18],
        VideoCodec.Av1 => [36, 30, 24, 18],
        VideoCodec.Vp9 => [40, 33, 27, 20],
        _ => [28, 23, 19, 16]
    };

    public bool ShowQuality => !HasMixedPresets && SelectedJob?.Job is { } j
        && j.Settings.Video.RateControl == RateControl.ConstantQuality
        && j.Settings.Video.Codec is VideoCodec.H264 or VideoCodec.Hevc or VideoCodec.Av1 or VideoCodec.Vp9
        && !EncodeSettings.IsAudioOnly(j.Settings.Container);

    /// <summary>Kaliteyi program kendisi belirliyorsa (hedef boyut, hedef kalite) kalite seçimi yerine "otomatik" yazar; nedeni ipucundadır.</summary>
    public bool ShowTargetSizeNote => !HasMixedPresets && TargetSizeNote.Length > 0;
    public string TargetSizeNote => SelectedJob?.Job.Settings switch
    {
        { Video.RateControl: RateControl.TargetSize } s =>
            Loc.T("Bu ön ayar hedef boyut kullanıyor: çıktı {0} MB'ı geçmeyecek şekilde kalite otomatik ayarlanır.", Format.Number(s.Video.TargetSizeMb)),
        { Video: { RateControl: RateControl.TargetQuality, Codec: VideoCodec.H264 or VideoCodec.Hevc or VideoCodec.Av1 or VideoCodec.Vp9 } } s when !EncodeSettings.IsAudioOnly(s.Container) && s.Container != Core.Models.Container.Gif =>
            Loc.T("Bu ön ayar hedef kalite kullanıyor: kodlamadan önce videodan kısa örnekler ölçülür ve VMAF {0:0} puanını tutturan en küçük dosya ayarı bulunur.", s.Video.TargetVmaf),
        _ => ""
    };

    private bool _buildingLevels;

    private void BuildQualityLevels()
    {
        OnPropertyChanged(nameof(ShowQuality));
        OnPropertyChanged(nameof(ShowTargetSizeNote));
        OnPropertyChanged(nameof(TargetSizeNote));
        var job = SelectedJob?.Job;
        if (job is null || !ShowQuality) { QualityLevels = []; return; }

        var scale = QualityScale(job.Settings.Video.Codec);
        var levels = new List<QualityLevel>();
        for (var i = 0; i < 4; i++)
        {
            var size = "";
            if (job.Media is { } m)
            {
                var s = Core.Transcoding.SettingsNormalizer.Normalize(job.Settings, m).Settings;
                s.Video.Quality = scale[i];
                size = "≈ " + Format.Bytes(Core.Transcoding.TargetSizeCalculator.EstimateBytes(s, m));
            }
            levels.Add(new QualityLevel(LevelNames[i].Name, LevelNames[i].Hint, scale[i])
            {
                SizeText = size,
                ScaleHint = Loc.T("Kalite değeri: {0} (düşük sayı daha iyi görüntü verir)", scale[i])
            });
        }
        _buildingLevels = true;
        QualityLevels = levels;
        SelectedQuality = levels.OrderBy(l => Math.Abs(l.Value - job.Settings.Video.Quality)).First();
        _buildingLevels = false;
    }

    partial void OnSelectedQualityChanged(QualityLevel? value)
    {
        if (_buildingLevels || value is null) return;
        foreach (var j in Targets.Where(j => j.CanEdit))
        {
            j.Job.Settings.Video.Quality = value.Value;
            j.MarkEdited();
        }
        NotifySelection();
        RefreshTotals();
        ScheduleSave();
    }

    [RelayCommand] private void ClearFilters() { SelectedFilter = Filters[0]; SearchText = ""; }
    [RelayCommand] private void OpenPresetsPage() => _nav.NavigateByKey("presets");
    [RelayCommand] private void OpenExportPage() => _nav.NavigateByKey("export");
    [RelayCommand] private void OpenAppSettings() => _nav.NavigateByKey("settings");
    [RelayCommand]
    private void ClearSelection()
    {
        var keep = SelectedJob ?? _selection.FirstOrDefault();
        if (keep is not null) Select([keep]);
        else SetSelection([]);
    }

    [RelayCommand]
    private void OpenSettings()
    {
        if (SelectedJob is { } vm) OpenSettingsFor(vm);
    }

    /// <summary>
    /// Dosyanın kendi sayfasını açar: ayarlar, dosya bilgisi ve günlük. Dönüştürülmekte olan dosyanın ayarları
    /// salt okunurdur, bu yüzden sayfası günlükle açılır.
    /// </summary>
    public void OpenSettingsFor(JobViewModel vm, string? tab = null)
    {
        var selected = _selection.ToList();
        var page = new SettingsViewModel(_services, _nav, vm.FileName,
            Loc.T("Ön ayar: {0} · değişiklikler yalnızca bu dosyaya uygulanır", vm.Job.Preset.Name),
            () => vm.Job.Settings, vm.Job.Media,
            () => { if (vm.CanEdit) vm.MarkEdited(); ScheduleSave(); },
            job: vm,
            applyToAll: () => CopySettings(vm, Jobs.Where(j => j.Job.Status is not (JobStatus.Completed or JobStatus.Skipped))),
            applyToSelected: selected.Count > 1 && selected.Contains(vm) ? () => CopySettings(vm, selected.Where(Jobs.Contains)) : null,
            selectedCount: selected.Count,
            openPreview: vm.Job.Media is { HasVideo: true } ? () => OpenPreviewFor(vm, fromSettings: true) : null);
        page.OpenTab(tab ?? (vm.CanEdit ? "settings" : "log"));
        _nav.Navigate(page);
    }

    /// <summary>
    /// Bir dosyanın ayarlarını ötekilere verir (kesim noktaları hariç). Sorunlu ve iptal edilmiş dosyalar da
    /// yeni ayarlarla "Hazır"a döner: "Tümünü başlat" onları da çalıştırır, eski ayarla kalmamalılar.
    /// </summary>
    private void CopySettings(JobViewModel source, IEnumerable<JobViewModel> targets)
    {
        var others = targets.Where(j => !ReferenceEquals(j, source)).ToList();
        var rows = others.Where(j => j.CanEdit).ToList();
        var busy = others.Count - rows.Count;
        if (rows.Count == 0)
        {
            _nav.ShowBanner(Loc.T("Uygulanacak başka dosya yok."), BannerKind.Info);
            return;
        }
        var before = rows.Select(j => (Row: j, j.Job.Preset, j.Job.Settings, j.Job.IsCustomized)).ToList();
        foreach (var j in rows)
        {
            j.MarkEdited();
            j.Job.CopySettingsFrom(source.Job);
            j.Refresh();
        }
        Changed();
        var text = Loc.T("Ayarlar {0} dosyaya daha uygulandı.", rows.Count);
        if (busy > 0) text += " " + Loc.T("Dönüştürülmekte olan {0} dosya değişmedi.", busy);
        _nav.ShowBanner(text, BannerKind.Success, Loc.T("Geri al"), () =>
        {
            foreach (var (row, preset, settings, customized) in before.Where(b => b.Row.CanEdit))
            {
                (row.Job.Preset, row.Job.Settings, row.Job.IsCustomized) = (preset, settings, customized);
                row.Refresh();
            }
            Changed();
        });

        void Changed()
        {
            OnPropertyChanged(nameof(SelectedPreset));
            NotifySelection();
            BuildQualityLevels();
            RefreshTotals();
            ScheduleSave();
        }
    }

    /// <summary>Seçili dosyanın şimdiki ayarlarla nasıl görüneceğini gösteren sayfayı açar ve ilk önizlemeyi başlatır.</summary>
    [RelayCommand]
    private void OpenPreview()
    {
        if (SelectedJob is { } vm) OpenPreviewFor(vm, fromSettings: false);
    }

    public void OpenPreviewFor(JobViewModel vm, bool fromSettings = false)
    {
        if (vm.Job.Media is null)
        {
            _nav.ShowBanner(Loc.T("Önizleme için dosyanın analiz edilmiş olması gerekir."), BannerKind.Info);
            return;
        }
        var page = new PreviewViewModel(_services, _nav, vm, openSettings: fromSettings ? null : () => OpenSettingsFor(vm));
        _nav.Navigate(page);
        _ = page.RenderAsync();
    }

    /// <summary>Eski ve yeni videoyu yan yana oynatan sayfayı açar.</summary>
    [RelayCommand]
    private void OpenCompare(object? row)
    {
        if ((row as JobViewModel ?? SelectedJob) is not { } vm) return;
        SelectedJob = vm;
        if (vm.Job.Media is null)
        {
            _nav.ShowBanner(Loc.T("Karşılaştırma için dosyanın analiz edilmiş olması gerekir."), BannerKind.Info);
            return;
        }
        var page = new CompareViewModel(_services, _nav, vm);
        _nav.Navigate(page);
        _ = page.StartAsync();
    }

    [RelayCommand]
    private void CopyCommand()
    {
        if (SelectedJob is not { } vm) return;
        _nav.Copy(vm.CommandText, Loc.T("Komut panoya kopyalandı."));
    }

    // ------------------------------------------------------------ satır içi hızlı işlemler

    [RelayCommand]
    private void OpenRowSettings(object? row)
    {
        if (row is not JobViewModel vm) return;
        SelectedJob = vm;
        OpenSettingsFor(vm);
    }

    /// <summary>Dosyanın sayfasını medya bilgisi açık olarak gösterir.</summary>
    [RelayCommand]
    private void OpenInfo()
    {
        if (SelectedJob is { } vm) OpenSettingsFor(vm, "info");
    }

    /// <summary>Dosyanın sayfasını günlük açık olarak gösterir. Satırdaki düğme satırı seçmediğinden satır parametreyle gelir.</summary>
    [RelayCommand]
    private void OpenLog(object? row)
    {
        if ((row as JobViewModel ?? SelectedJob) is not { } vm) return;
        SelectedJob = vm;
        OpenSettingsFor(vm, "log");
    }

    [RelayCommand]
    private void OpenRowPreview(object? row)
    {
        if (row is not JobViewModel vm) return;
        SelectedJob = vm;
        OpenPreviewFor(vm);
    }

    [RelayCommand]
    private Task StartRow(object? row)
    {
        if (row is not JobViewModel vm) return Task.CompletedTask;
        if (vm.Job.Status is JobStatus.Completed or JobStatus.Skipped && vm.Job.Media is not null) Restart(vm.Job);
        return StartJobsAsync([vm]);
    }

    /// <summary>
    /// Bitmiş satırı "Hazır"a döndürür. Atlanan satırı yeniden başlatan kullanıcı nedenini görmüştür: dosya daha önce
    /// denenip küçülmemiş olsa da bu kez kodlanır.
    /// </summary>
    private static void Restart(ConversionJob job)
    {
        if (job.Status == JobStatus.Skipped) job.IgnoreEarlierAttempt = true;
        job.ResetForRun();
        job.Status = JobStatus.Ready;
    }

    [RelayCommand]
    private void StopRow(object? row)
    {
        if (row is JobViewModel vm && vm.Job.IsActive) _services.Engine.CancelJob(vm.Job);
    }

    [RelayCommand]
    private void RemoveRow(object? row)
    {
        if (row is not JobViewModel vm || !Jobs.Contains(vm)) return;
        var index = Jobs.IndexOf(vm);
        if (vm.Job.IsActive) _services.Engine.CancelJob(vm.Job);
        Jobs.Remove(vm);
        if (ReferenceEquals(SelectedJob, vm))
            SelectedJob = Jobs.Count == 0 ? null : Jobs[Math.Clamp(index, 0, Jobs.Count - 1)];
    }

    [RelayCommand]
    private void OpenRowOutput(object? row)
    {
        if (row is JobViewModel vm) OpenOutputPath(vm.Job.OutputPath);
    }

    [RelayCommand]
    private Task RetryFailed()
    {
        var failed = Jobs.Where(j => j.Job.Status == JobStatus.Failed && j.Job.Media is not null).ToList();
        if (failed.Count == 0) return Task.CompletedTask;
        foreach (var j in failed)
        {
            j.Job.ResetForRun();
            j.Job.Status = JobStatus.Ready;
        }
        return StartJobsAsync(failed);
    }

    // ------------------------------------------------------------ çalıştırma

    [RelayCommand]
    private Task Start() => StartJobsAsync(Jobs);

    /// <summary>Yalnızca seçili dosyaları dönüştürür. Bitmiş ya da sorunlu olanlar baştan başlar.</summary>
    [RelayCommand]
    private Task StartSelected()
    {
        var targets = Targets.ToList();
        foreach (var j in targets.Where(j => j.Job.Status is JobStatus.Completed or JobStatus.Skipped && j.Job.Media is not null)) Restart(j.Job);
        return StartJobsAsync(targets);
    }

    /// <summary>
    /// Verilen satırlardan başlatılabilir olanları dönüştürür. Kuyruk zaten çalışıyorsa onları çalışan tura ekler;
    /// çalışmıyorsa yeni bir tur başlatır ve tur bitene kadar (sonradan eklenenler dahil) bekler.
    /// </summary>
    public async Task StartJobsAsync(IEnumerable<JobViewModel> rows, bool quiet = false)
    {
        if (FFmpegMissing)
        {
            if (!quiet) _nav.ShowBanner(Loc.T("FFmpeg bulunamadı. Ayarlar ekranından FFmpeg klasörünü seçin."), BannerKind.Warning);
            return;
        }
        var jobs = rows.Select(j => j.Job).Where(j => j.CanStart && j.Media is not null).ToList();
        if (jobs.Count == 0)
        {
            if (!quiet) _nav.ShowBanner(IsRunning ? Loc.T("Seçilen dosyalar zaten sırada ya da dönüştürülüyor.") : Loc.T("Başlatılacak dosya yok."), BannerKind.Info);
            return;
        }

        if (IsRunning)
        {
            var late = jobs.Where(j => !_services.Engine.TryEnqueue(j)).ToList();
            if (late.Count == 0) return;
            // Tur tam o anda bitti: bitişini bekleyip kalanlarla yeni tur başlat
            await _run;
            jobs = late.Where(j => j.CanStart).ToList();
            if (jobs.Count == 0 || IsRunning) return;
        }

        IsRunning = true;
        IsPaused = false;
        var options = _services.Settings.Batch;
        GpuParallel = options.GpuParallel;
        CpuParallel = options.CpuParallel;
        // RunAsync'in ilk bölümü burada, eşzamanlı çalışır: döndüğünde motor yeni iş kabul etmeye başlamıştır.
        var run = _services.Engine.RunAsync(jobs, options);
        _run = run;
        try
        {
            var summary = await run;
            QueueCompleted?.Invoke(summary);
        }
        catch (Exception ex)
        {
            _nav.ShowBanner(Loc.T("Kuyruk başlatılamadı: ") + ex.Message, BannerKind.Warning);
        }
        finally
        {
            IsRunning = false;
            IsPaused = false;
            RefreshTotals();
            TrySaveQueue();
        }
    }

    [RelayCommand]
    private void PauseResume()
    {
        if (!IsRunning) return;
        if (IsPaused) _services.Engine.ResumeAll(); else _services.Engine.PauseAll();
        IsPaused = _services.Engine.IsPaused;
    }

    [RelayCommand] private void Stop() => _services.Engine.CancelAll();

    /// <summary>Uygulama kapanırken: işleri durdurur ve ffmpeg'in geçici dosyalarını silmesini bekler.</summary>
    public async Task StopAndWaitAsync()
    {
        _services.Engine.CancelAll();
        try { await _run.WaitAsync(TimeSpan.FromSeconds(15)); }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException) { }
    }

    /// <summary>Seçili dosyaları durdurur: dönüştürülen iptal edilir, sırada bekleyen "Hazır"a döner.</summary>
    [RelayCommand]
    private void StopSelected()
    {
        foreach (var j in Targets.Where(j => j.Job.IsActive)) _services.Engine.CancelJob(j.Job);
    }

    [RelayCommand]
    private void ChangeParallel(string delta)
    {
        var d = delta == "+" ? 1 : -1;
        _services.Settings.Batch.GpuParallel = Math.Clamp(_services.Settings.Batch.GpuParallel + d, 1, 8);
        GpuParallel = _services.Settings.Batch.GpuParallel;
        _services.Engine.GpuGate.Limit = GpuParallel;
    }

    [RelayCommand]
    private void ChangeCpuParallel(string delta)
    {
        var d = delta == "+" ? 1 : -1;
        _services.Settings.Batch.CpuParallel = Math.Clamp(_services.Settings.Batch.CpuParallel + d, 1, 8);
        CpuParallel = _services.Settings.Batch.CpuParallel;
        _services.Engine.CpuGate.Limit = CpuParallel;
    }

    [RelayCommand]
    private void RemoveSelected()
    {
        var targets = Targets.ToList();
        if (targets.Count == 0) return;
        var index = Jobs.IndexOf(targets[0]);
        foreach (var j in targets)
        {
            // Dönüştürülüyorsa önce durdur; motor geçici dosyayı arkada temizler, sonuç Geçmiş'e yazılır.
            if (j.Job.IsActive) _services.Engine.CancelJob(j.Job);
            Jobs.Remove(j);
        }
        SelectedJob = Jobs.Count == 0 ? null : Jobs[Math.Clamp(index, 0, Jobs.Count - 1)];
    }

    [RelayCommand]
    private void ClearFinished()
    {
        foreach (var j in Jobs.Where(j => j.Job.Status is JobStatus.Completed or JobStatus.Skipped).ToList()) Jobs.Remove(j);
        if (SelectedJob is null || !Jobs.Contains(SelectedJob)) SelectedJob = Jobs.FirstOrDefault();
    }

    // ------------------------------------------------------------ sıralama

    /// <summary>"up", "down", "top", "bottom": seçili satırları kendi aralarındaki sırayı koruyarak taşır.</summary>
    [RelayCommand]
    private void Move(string direction)
    {
        var selected = Targets.Where(Jobs.Contains).OrderBy(j => Jobs.IndexOf(j)).ToList();
        if (selected.Count == 0 || selected.Count == Jobs.Count) return;
        var primary = SelectedJob;

        switch (direction)
        {
            case "top":
                for (var i = 0; i < selected.Count; i++) MoveTo(selected[i], i);
                break;
            case "bottom":
                for (var i = selected.Count - 1; i >= 0; i--) MoveTo(selected[i], Jobs.Count - (selected.Count - i));
                break;
            case "up":
                // Blok en üste dayanmışsa hiçbir şey taşınmaz; yoksa seçili satırlar birbirinin önüne geçerdi.
                if (Jobs.IndexOf(selected[0]) == 0) break;
                foreach (var j in selected) MoveTo(j, Jobs.IndexOf(j) - 1);
                break;
            case "down":
                if (Jobs.IndexOf(selected[^1]) == Jobs.Count - 1) break;
                for (var i = selected.Count - 1; i >= 0; i--) MoveTo(selected[i], Jobs.IndexOf(selected[i]) + 1);
                break;
        }

        // Süzgeç açıkken taşıma, görünümde "çıkar + ekle" olarak işlenir ve seçim düşer
        _selection = selected;
        SelectedJob = primary is not null && Jobs.Contains(primary) ? primary : selected[0];
        ReselectRequested?.Invoke(selected);
        NotifySelection();
    }

    /// <summary>
    /// Sürükleyip bırakma: satırları (kendi aralarındaki sırayı koruyarak) hedef satırın önüne ya da arkasına taşır.
    /// Yer, görünen listeye göre değil asıl kuyruğa göre hesaplanır; süzgeç ya da arama açıkken de doğru yere düşer.
    /// </summary>
    /// <returns>Sıra değiştiyse true.</returns>
    public bool MoveRows(IReadOnlyList<JobViewModel> rows, JobViewModel target, bool after)
    {
        var moving = rows.Where(Jobs.Contains).Distinct().OrderBy(j => Jobs.IndexOf(j)).ToList();
        if (moving.Count == 0 || !Jobs.Contains(target)) return false;

        var rest = Jobs.Where(j => !moving.Contains(j)).ToList();
        // Hedef taşınanlardan biriyse (seçimin kendi üstüne bırakılması) blok, hedefin durduğu yerde toplanır.
        var insertAt = moving.Contains(target)
            ? Jobs.Take(Jobs.IndexOf(target)).Count(j => !moving.Contains(j))
            : rest.IndexOf(target) + (after ? 1 : 0);
        var desired = rest.Take(insertAt).Concat(moving).Concat(rest.Skip(insertAt)).ToList();
        if (desired.SequenceEqual(Jobs)) return false;

        var primary = SelectedJob;
        for (var i = 0; i < desired.Count; i++) MoveTo(desired[i], i);

        _selection = moving;
        SelectedJob = primary is not null && moving.Contains(primary) ? primary : moving[0];
        ReselectRequested?.Invoke(moving);
        NotifySelection();
        return true;
    }

    /// <summary>
    /// Kuyruğu verilen ölçüte göre yeniden dizer: "name", "size" (büyük önce), "size-asc", "duration" (kısa önce),
    /// "folder", "status". Liste yalnızca görünüş değil işlem sırasıdır; sıralamak, dosyaların dönüştürülme sırasını
    /// da değiştirir (çalışan iş yerinde kalır, bekleyenler yeni sıraya göre başlar). Eşit olanlar eski sırasını korur.
    /// </summary>
    [RelayCommand]
    private void Sort(string key)
    {
        if (Jobs.Count < 2) return;
        var names = NaturalComparer.Instance;
        IEnumerable<JobViewModel> ordered = key switch
        {
            "size" => Jobs.OrderByDescending(j => j.SourceBytes),
            "size-asc" => Jobs.OrderBy(j => j.SourceBytes),
            "duration" => Jobs.OrderBy(j => j.Job.Media?.Duration ?? TimeSpan.MaxValue),
            "folder" => Jobs.OrderBy(j => Path.GetDirectoryName(j.SourcePath), names).ThenBy(j => j.FileName, names),
            "status" => Jobs.OrderBy(j => j.Job.Status switch
            {
                JobStatus.Running or JobStatus.Paused => 0,
                JobStatus.Queued => 1,
                JobStatus.Ready or JobStatus.Analyzing => 2,
                JobStatus.Failed => 3,
                JobStatus.Canceled => 4,
                JobStatus.Skipped => 5,
                _ => 6
            }),
            _ => Jobs.OrderBy(j => j.FileName, names)
        };
        var desired = ordered.ToList();
        if (desired.SequenceEqual(Jobs)) return;

        var selected = _selection.Where(Jobs.Contains).ToList();
        var primary = SelectedJob;
        for (var i = 0; i < desired.Count; i++) MoveTo(desired[i], i);

        // Taşıma, listede "çıkar + ekle" olarak işlenir ve seçim düşer; geri kurulur.
        if (selected.Count == 0 && primary is not null) selected.Add(primary);
        if (selected.Count == 0) return;
        _selection = selected;
        SelectedJob = primary is not null && Jobs.Contains(primary) ? primary : selected[0];
        ReselectRequested?.Invoke(selected);
        NotifySelection();
    }

    private void MoveTo(JobViewModel job, int index)
    {
        var from = Jobs.IndexOf(job);
        index = Math.Clamp(index, 0, Jobs.Count - 1);
        if (from >= 0 && from != index) Jobs.Move(from, index);
    }

    // ------------------------------------------------------------ hata düzeltme

    /// <param name="row">
    /// Düğmesine basılan satır. Satırdaki düğmeye tıklamak satırı seçmez; bu yüzden seçime güvenilmez.
    /// Tür bilerek object: liste bir satırı geri dönüştürürken parametre kısa süre WPF'in "{DisconnectedItem}"
    /// nesnesi olur ve türü belli bir RelayCommand bunu görünce istisna fırlatır.
    /// </param>
    [RelayCommand]
    private void ApplyFix(object? row)
    {
        if ((row as JobViewModel ?? SelectedJob) is not { } vm || vm.Job.Status != JobStatus.Failed) return;
        var job = vm.Job;
        var s = job.Settings;
        switch (job.FixAction)
        {
            case FixAction.UseCpuEncoder: s.Video.Backend = EncoderBackend.Cpu; break;
            case FixAction.UseMkv: s.Container = Core.Models.Container.Mkv; break;
            case FixAction.DownmixStereo: s.Audio.Channels = 2; break;
            case FixAction.UseEightBit: s.Video.TenBit = false; s.Video.Profile = null; break;
            case FixAction.DropSubtitles: s.Subtitles.Mode = SubtitleMode.Drop; break;
            case FixAction.ClearCustomArguments: s.Custom = new CustomArguments(); break;
            default:
                // Tek tıkla düzeltilemiyor: ayarları aç. Dosya okunamadıysa açılacak ayar da yoktur.
                if (job.Media is null) return;
                SelectedJob = vm;
                OpenSettings();
                return;
        }
        vm.MarkEdited();
        ScheduleSave();
        if (IsRunning && _services.Engine.TryEnqueue(job))
            _nav.ShowBanner(Loc.T("Düzeltme uygulandı; dosya yeniden sıraya alındı."), BannerKind.Success);
        else
            _nav.ShowBanner(Loc.T("Düzeltme uygulandı; dosya yeniden başlatılmaya hazır."), BannerKind.Success);
    }

    [RelayCommand]
    private void OpenOutput() => OpenOutputPath(SelectedJob?.Job.OutputPath);

    private void OpenOutputPath(string? path)
    {
        if (path is null) return;
        if (File.Exists(path)) Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        else if (Path.GetDirectoryName(path) is { } dir && Directory.Exists(dir)) Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
        else _nav.ShowBanner(Loc.T("Çıktı dosyası artık yerinde değil."), BannerKind.Info);
    }

    [RelayCommand]
    private void OpenSource()
    {
        var path = SelectedJob?.SourcePath;
        if (path is not null && File.Exists(path))
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
    }

    [RelayCommand]
    private void ResetSelected()
    {
        foreach (var j in Targets.Where(j => j.Job.IsFinished))
        {
            Restart(j.Job);
            if (j.Job.Media is null) j.Job.Status = JobStatus.Failed;
        }
    }

    // ------------------------------------------------------------ kalıcılık

    /// <param name="Parts">Birleştirilmiş işte bütün parçalar; tek dosyada null (eski kayıtlarda da yoktur).</param>
    private sealed record SavedJob(string SourcePath, string? SourceRoot, string PresetId, EncodeSettings Settings, bool IsCustomized, List<string>? Parts = null, string? OutputFolder = null);

    public void SaveQueue()
    {
        // Bitenler Geçmiş'te durur; yarım kalan, bekleyen ve sorunlu olanlar bir sonraki açılışta geri gelir.
        var items = Jobs.Where(j => j.Job.Status is not (JobStatus.Completed or JobStatus.Skipped))
                        .Select(j => new SavedJob(j.SourcePath, j.Job.SourceRoot, j.Job.Preset.Id, j.Job.Settings, j.Job.IsCustomized,
                            j.Job.IsMerged ? j.Job.Parts.ToList() : null, j.Job.OutputFolder))
                        .ToList();
        _services.Store.Save("queue.json", items);
    }

    /// <summary>Kuyruk yalnızca kapanışta kaydedilirse çökme ya da elektrik kesintisinde kaybolur; değiştikçe de yazılır.</summary>
    private void ScheduleSave()
    {
        if (_restoring) return;
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void TrySaveQueue()
    {
        try { SaveQueue(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private bool _restoring;

    public async Task RestoreQueueAsync()
    {
        var items = _services.Store.Load("queue.json", () => new List<SavedJob>());
        var restored = new List<JobViewModel>();
        _restoring = true;
        try
        {
            foreach (var i in items.Where(i => i.SourcePath is not null && File.Exists(i.SourcePath)))
            {
                var preset = _services.Presets.Find(i.PresetId) ?? _services.Presets.Default(null);
                var job = i.Parts is { Count: > 1 } parts ? new ConversionJob(parts, preset) : new ConversionJob(i.SourcePath, preset, i.SourceRoot) { OutputFolder = i.OutputFolder };
                job.Settings = i.Settings ?? preset.Settings.Clone();
                job.IsCustomized = i.IsCustomized;
                restored.Add(Add(job));
            }
        }
        finally { _restoring = false; }
        if (restored.Count == 0) return;
        SelectedJob = restored[0];
        if (!FFmpegMissing) await Task.WhenAll(restored.Select(AnalyzeAsync));
    }

    public void ReloadPresets()
    {
        Grouping.Sync(Presets, _services.Presets.All, PresetsView);
        OnPropertyChanged(nameof(SelectedPreset));
        OnPropertyChanged(nameof(DefaultPresetName));
    }

    public void NotifyFFmpegChanged()
    {
        OnPropertyChanged(nameof(FFmpegMissing));
        OnPropertyChanged(nameof(HardwareSummary));
        if (FFmpegMissing) return;

        // FFmpeg yokken eklenen dosyalar "Analiz"de kalmıştı; şimdi okunabilirler.
        var pending = Jobs.Where(j => j.Job.Media is null && j.Job.Status is JobStatus.Analyzing or JobStatus.Failed).ToList();
        foreach (var j in pending)
        {
            j.Job.ResetForRun();
            j.Job.Status = JobStatus.Analyzing;
        }
        _ = Task.WhenAll(pending.Select(AnalyzeAsync));
    }
}
