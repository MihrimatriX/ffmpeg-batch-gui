using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FFmpegBatchGui.App.Infrastructure;
using FFmpegBatchGui.App.Services;
using FFmpegBatchGui.Core.Models;
using FFmpegBatchGui.Core.Probing;
using FFmpegBatchGui.Core.Queue;
using FFmpegBatchGui.Core.Transcoding;

namespace FFmpegBatchGui.App.ViewModels;

public sealed record QualityLevel(string Name, string Hint, int Value)
{
    public string SizeText { get; init; } = "";
    public override string ToString() => Name;
}

/// <summary>Kuyruk ekranı: dosya ekleme, analiz, süzme, hızlı ayarlar ve başlat/duraklat/durdur.</summary>
public sealed partial class QueueViewModel : ObservableObject, ISearchable
{
    private readonly AppServices _services;
    private readonly INavigator _nav;
    private readonly SemaphoreSlim _probeGate = new(4);
    private readonly Avalonia.Threading.DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private List<JobViewModel> _selection = [];
    private Task _run = Task.CompletedTask;

    public QueueViewModel(AppServices services, INavigator nav)
    {
        _services = services;
        _nav = nav;
        Editor = new SettingsViewModel(services, nav, "", "", () => EditLead?.Job.Settings ?? NoSettings, null, OnEditorChanged,
            writeTo: () => EditTargets.Where(j => j.CanEdit).Select(j => j.Job.Settings).ToList(),
            liveMedia: () => EditLead?.Job.Media);
        Filters =
        [
            new("all", Loc.T("Tümü")), new("run", Loc.T("Dönüştürülüyor")), new("queued", Loc.T("Sırada")),
            new("done", Loc.T("Bitti")), new("err", Loc.T("Sorunlu"))
        ];
        _selectedFilter = Filters[0];
        Presets = new ObservableCollection<Preset>(services.Presets.All);
        Jobs.CollectionChanged += (_, _) =>
        {
            // Motor sıradaki işi seçerken listedeki yeri okur
            for (var i = 0; i < Jobs.Count; i++) Jobs[i].Job.QueuePosition = i;
            RefreshView();
            UpdateCounts();
            OnPropertyChanged(nameof(IsEmpty));
            // Seçim yokken yan panel bütün listeyi gösterir: liste değişince o da değişir.
            if (IsAllFiles)
            {
                NotifySelection();
                OnPropertyChanged(nameof(SelectedPreset));
                BuildQualityLevels();
            }
            ScheduleSave();
        };
        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); TrySaveQueue(); };
        services.Engine.JobFinished += _ => Ui.Post(UpdateCounts);
        services.EncodersChanged += () => Ui.Post(() =>
        {
            foreach (var j in Jobs) j.Refresh();
            OnPropertyChanged(nameof(HardwareSummary));
            OnPropertyChanged(nameof(FFmpegMissing));
        });

        var timer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        timer.Tick += (_, _) => RefreshTotals();
        timer.Start();
    }

    public ObservableCollection<JobViewModel> Jobs { get; } = [];
    /// <summary>Listede görünen satırlar: <see cref="Jobs"/>'un süzgeçten ve aramadan geçenleri, aynı sırayla.</summary>
    public ObservableCollection<JobViewModel> View { get; } = [];

    /// <summary>
    /// Görünen listeyi <see cref="Jobs"/> ile eşitler. Satırlar yeniden kurulmaz; yalnızca eklenir, çıkarılır ya da
    /// taşınır, böylece seçim ve kaydırma konumu korunur.
    /// </summary>
    private void RefreshView()
    {
        var wanted = Jobs.Where(PassesFilter).ToList();
        var keep = wanted.ToHashSet();
        for (var i = View.Count - 1; i >= 0; i--)
            if (!keep.Contains(View[i])) View.RemoveAt(i);
        for (var i = 0; i < wanted.Count; i++)
        {
            var at = View.IndexOf(wanted[i]);
            if (at < 0) View.Insert(i, wanted[i]);
            else if (at != i) View.Move(at, i);
        }
    }
    public IReadOnlyList<FilterOption> Filters { get; }
    public ObservableCollection<Preset> Presets { get; }
    public bool IsEmpty => Jobs.Count == 0;
    public bool FFmpegMissing => !_services.Locator.IsAvailable;
    public string HardwareSummary => _services.HardwareSummary;

    [ObservableProperty] private FilterOption _selectedFilter;
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private JobViewModel? _selectedJob;
    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private bool _isPaused;
    /// <summary>"Medya ayrıntıları" açık mı? Seçim değişse de açık kalır: dosyaları sırayla incelemek için.</summary>
    [ObservableProperty] private bool _showDetails;
    [ObservableProperty] private string _summaryText = Loc.T("Dosya ekleyerek başlayın.");
    [ObservableProperty] private double _overallProgress;
    [ObservableProperty] private string _runningPill = "";
    [ObservableProperty] private IReadOnlyList<QualityLevel> _qualityLevels = [];
    [ObservableProperty] private QualityLevel? _selectedQuality;

    public string SearchPlaceholder => Loc.T("Kuyrukta ara");
    public bool HasSelection => SelectedJob is not null;
    /// <summary>Hiçbir satır seçili değil: yan paneldeki biçim ve kalite seçimi listedeki bütün dosyalara uygulanır.</summary>
    public bool IsAllFiles => SelectedJob is null && _selection.Count == 0;
    /// <summary>Yan panelin kime uygulandığını söyleyen cümle.</summary>
    public string SelectionText => IsAllFiles ? Loc.T("Buradaki seçimler listedeki bütün dosyalara uygulanır.")
        : IsMultiSelect ? Loc.T("Buradaki seçimler seçili dosyaların hepsine uygulanır.")
        : Loc.T("Buradaki seçimler yalnızca bu dosyaya uygulanır.");
    /// <summary>Çıktıların nereye kaydedileceği, tek satırda; ayrıntısı "Kayıt yeri" sayfasında.</summary>
    public string DestinationText => _services.Settings.Batch switch
    {
        { Destination: DestinationMode.BesideSource } o => Loc.T("Her dosyanın yanındaki “{0}” klasörü", o.BesideSourceFolderName),
        { OutputRoot.Length: > 0 } o => o.OutputRoot,
        _ => Loc.T("Klasör seçilmedi")
    };
    /// <summary>Birden çok satır seçiliyken yan panelde "birleştir" düğmesi görünür.</summary>
    public bool CanMerge => _selection.Count > 1;
    public string MergeLabel => Loc.T("{0} dosyayı tek dosyada birleştir", _selection.Count);
    public bool IsMergedSelected => SelectedJob?.Job.IsMerged == true;

    public event Action<BatchSummary>? QueueCompleted;
    /// <summary>Satırlar taşındıktan sonra görünümün çoklu seçimi geri kurması için.</summary>
    public event Action<IReadOnlyList<JobViewModel>>? ReselectRequested;

    partial void OnSelectedFilterChanged(FilterOption value) => RefreshView();
    partial void OnSearchTextChanged(string value) => RefreshView();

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
        _selection = selection.ToList();
        NotifySelection();
    }

    private void NotifySelection()
    {
        OnPropertyChanged(nameof(IsAllFiles));
        OnPropertyChanged(nameof(SelectionText));
        OnPropertyChanged(nameof(CanMerge));
        OnPropertyChanged(nameof(MergeLabel));
        OnPropertyChanged(nameof(IsMultiSelect));
        OnPropertyChanged(nameof(SelectionTitle));
        OnPropertyChanged(nameof(CanEditSettings));
        Editor.Refresh();
        NotifySelectionTotals();
    }

    private void NotifySelectionTotals()
    {
        OnPropertyChanged(nameof(SelectionSourceText));
        OnPropertyChanged(nameof(SelectionEstimateText));
        OnPropertyChanged(nameof(SelectionRatio));
        OnPropertyChanged(nameof(DestinationText));
    }

    /// <summary>Seçimi kaldırır: yan panel yeniden bütün dosyalara uygulanır.</summary>
    [RelayCommand]
    private void ClearSelection()
    {
        _selection = [];
        SelectedJob = null;
        ReselectRequested?.Invoke([]);
        NotifySelection();
    }

    // ---- yan panelin başlığı ve boyut karşılaştırması: tek dosyada o dosya, yoksa seçilenlerin ya da hepsinin toplamı

    /// <summary>Birden çok satır seçili: yan paneldeki ön ayar ve kalite seçimi hepsine uygulanır.</summary>
    public bool IsMultiSelect => _selection.Count > 1;
    public string SelectionTitle => IsAllFiles ? Loc.T("Tüm dosyalar ({0})", Jobs.Count)
        : IsMultiSelect ? Loc.T("{0} dosya seçili", _selection.Count) : SelectedJob?.FileName ?? "";

    private IEnumerable<JobViewModel> SizeTargets => EditTargets.Where(j => j.Job.Media is not null);
    public string SelectionSourceText => Format.Bytes(SizeTargets.Sum(j => j.Job.Media!.SizeBytes));

    public string SelectionEstimateText
    {
        get
        {
            var rows = SizeTargets.ToList();
            if (rows.Count == 1) return rows[0].EstimatedText;
            var estimate = rows.Sum(j => j.EstimatedBytes);
            return estimate > 0 ? "≈ " + Format.Bytes(estimate) : "—";
        }
    }

    public double SelectionRatio
    {
        get
        {
            var rows = SizeTargets.ToList();
            var source = rows.Sum(j => j.Job.Media!.SizeBytes);
            return source > 0 ? Math.Clamp(rows.Sum(j => j.EstimatedBytes) / (double)source, 0.02, 1) : 0;
        }
    }

    /// <summary>
    /// Kuyruğun üstündeki toplu iş panelinin metni. Çalışırken: kaç dosya bitti, ne kadar kaldı, toplam hız.
    /// Boştayken: bekleyen dosyaların toplam süresi, boyutu ve dönüştürülünce tahmini boyutu.
    /// </summary>
    [ObservableProperty] private string _batchText = "";

    private IEnumerable<JobViewModel> Targets => _selection.Count > 0 ? _selection : SelectedJob is null ? [] : [SelectedJob];
    /// <summary>
    /// Yan paneldeki biçim ve kalite seçiminin uygulanacağı satırlar: seçim varsa seçilenler, yoksa hepsi.
    /// Kaldırma, durdurma gibi geri alınamayan işler bunu değil <see cref="Targets"/>'ı kullanır: seçim yokken hiçbir şey yapmazlar.
    /// </summary>
    private IEnumerable<JobViewModel> EditTargets => IsAllFiles ? Jobs : Targets;
    /// <summary>Yan panelin kalite kartlarını ve notlarını belirleyen satır: seçili olan, yoksa listenin ilki.</summary>
    private JobViewModel? Lead => SelectedJob ?? Jobs.FirstOrDefault();

    /// <summary>
    /// Yan paneldeki ayrıntılı ayarlar. "Tüm ayarlar" sayfasıyla aynı şemadan üretilir; farkı, tek değişikliğin bütün
    /// hedef dosyalara (seçilenler, seçim yoksa hepsi) yazılmasıdır. Gösterilen değerler ilk düzenlenebilir hedeften okunur.
    /// </summary>
    public SettingsViewModel Editor { get; }
    /// <summary>Liste boşken panel gizlidir; şema yine de okuyacağı bir hedef ister.</summary>
    private static readonly EncodeSettings NoSettings = new();
    private JobViewModel? EditLead => EditTargets.FirstOrDefault(j => j.CanEdit) ?? Lead;
    /// <summary>Hedeflerin hepsi dönüştürülüyorsa ayrıntılı ayarlar kilitlenir.</summary>
    public bool CanEditSettings => EditTargets.Any(j => j.CanEdit);

    private void OnEditorChanged()
    {
        foreach (var j in EditTargets.Where(j => j.CanEdit).ToList()) j.MarkEdited();
        BuildQualityLevels();
        NotifySelectionTotals();
        ScheduleSave();
    }

    private bool PassesFilter(JobViewModel j)
    {
        if (!string.IsNullOrWhiteSpace(SearchText) && !j.FileName.Contains(SearchText.Trim(), StringComparison.CurrentCultureIgnoreCase)) return false;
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
        // Görünümü yalnızca süzgeç sonucu değişebilecekse yenile (sürekli yenileme çoklu seçimi bozar)
        var signature = HashCode.Combine(Jobs.Count, string.Join(',', Jobs.Select(j => (int)j.Job.Status)));
        if (signature != _statusSignature && (SelectedFilter.Key != "all" || !string.IsNullOrWhiteSpace(SearchText)))
            RefreshView();
        _statusSignature = signature;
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
        // Dosya dönüştürülmeye başlayınca ya da bitince ayrıntılı ayarların kilidi de değişir; ayrı bir olay yok.
        OnPropertyChanged(nameof(CanEditSettings));
        var active = Jobs.Where(j => j.Job.Status is JobStatus.Running or JobStatus.Paused or JobStatus.Queued).ToList();
        var running = Jobs.Count(j => j.Job.Status == JobStatus.Running);
        var pending = Jobs.Count(j => j.Job.CanStart);

        if (IsRunning && active.Count > 0)
        {
            var totalSec = active.Sum(j => j.Job.Media?.Duration.TotalSeconds ?? 0);
            var doneSec = active.Sum(j => (j.Job.Media?.Duration.TotalSeconds ?? 0) * j.Job.Progress);
            OverallProgress = totalSec > 0 ? doneSec / totalSec : 0;
            var speed = active.Where(j => j.Job.Speed > 0).Sum(j => j.Job.Speed);
            var remaining = speed > 0 ? TimeSpan.FromSeconds((totalSec - doneSec) / speed) : (TimeSpan?)null;
            SummaryText = Loc.T("{0} dosya · {1} tanesi aynı anda dönüştürülüyor", Jobs.Count, running) + (remaining is { } r ? Loc.T(" · yaklaşık {0} kaldı", Format.Duration(r)) : "");
            RunningPill = IsPaused ? Loc.T("Duraklatıldı") : Loc.T("{0} iş sürüyor · %{1:0}", running, OverallProgress * 100);
            var finished = Jobs.Count(j => j.Job.Status == JobStatus.Completed);
            BatchText = (IsPaused ? Loc.T("Duraklatıldı") + " · " : "")
                        + Loc.T("%{0:0} · {1} / {2} dosya bitti", OverallProgress * 100, finished, Jobs.Count)
                        + (remaining is { } left ? Loc.T(" · yaklaşık {0} kaldı", Format.Duration(left)) : "")
                        + (speed > 0 ? Loc.T(" · toplam {0}× hız", Format.Number(speed)) : "");
        }
        else
        {
            OverallProgress = 0;
            RunningPill = "";
            var done = Jobs.Count(j => j.Job.Status == JobStatus.Completed);
            SummaryText = Jobs.Count == 0
                ? Loc.T("Dosya ekleyerek başlayın.")
                : Loc.T("{0} dosya · {1} tanesi başlatılmayı bekliyor", Jobs.Count, pending) + (done > 0 ? Loc.T(" · {0} tanesi bitti", done) : "");
            var waiting = Jobs.Where(j => j.Job.CanStart && j.Job.Media is not null).ToList();
            BatchText = waiting.Count == 0
                ? Loc.T("Başlatılmayı bekleyen dosya yok.")
                : Loc.T("{0} dosya bekliyor · {1} · {2} → {3}", waiting.Count,
                    Format.Duration(TimeSpan.FromSeconds(waiting.Sum(j => j.Job.Media!.Duration.TotalSeconds))),
                    Format.Bytes(waiting.Sum(j => j.Job.Media!.SizeBytes)), "≈ " + Format.Bytes(waiting.Sum(j => j.EstimatedBytes)));
        }
        NotifySelectionTotals();
        UpdateCounts();
    }

    // ------------------------------------------------------------ ekleme

    [RelayCommand]
    private async Task AddFiles()
    {
        var files = await Ui.OpenFilesAsync(Loc.T("Dönüştürülecek dosyaları seçin"),
            Loc.T("Video ve ses|") + string.Join(';', MediaProbe.MediaExtensions.Select(e => "*" + e)) + Loc.T("|Tüm dosyalar|*.*"));
        if (files.Count > 0) await AddPathsAsync(files);
    }

    [RelayCommand]
    private async Task AddFolder()
    {
        var folders = await Ui.OpenFoldersAsync(Loc.T("Klasör seçin (alt klasörler de taranır)"), multiple: true);
        if (folders.Count > 0) await AddPathsAsync(folders);
    }

    /// <summary>
    /// Dosya ve klasörleri kuyruğa ekler, analiz eder. Kuyruk o sırada çalışıyorsa eklenenler beklemeden
    /// çalışan tura katılır. Eklenen satırları döndürür.
    /// </summary>
    public async Task<IReadOnlyList<JobViewModel>> AddPathsAsync(IEnumerable<string> paths, Preset? preset = null)
    {
        preset ??= _services.Presets.Default(_services.Settings.DefaultPresetId);
        var input = paths.ToList();

        // Büyük ya da ağ üzerindeki klasörlerde tarama uzun sürer; arayüz donmasın.
        var found = await Task.Run(() =>
        {
            var list = new List<(string File, string? Root)>();
            foreach (var path in input)
            {
                if (Directory.Exists(path))
                {
                    try
                    {
                        list.AddRange(Directory.EnumerateFiles(path, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
                            .Where(MediaProbe.IsMediaFile)
                            .Where(f => !f.Contains(".part.", StringComparison.OrdinalIgnoreCase))
                            .OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase)
                            .Select(f => (f, (string?)path)));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
                else if (File.Exists(path) && MediaProbe.IsMediaFile(path)) list.Add((path, null));
            }
            return list;
        });

        var existing = new HashSet<string>(Jobs.Select(j => j.SourcePath), StringComparer.OrdinalIgnoreCase);
        var added = new List<JobViewModel>();
        foreach (var (file, root) in found)
            if (existing.Add(file)) added.Add(Add(new ConversionJob(file, preset, root)));

        if (added.Count == 0)
        {
            if (input.Count > 0)
                _nav.ShowBanner(found.Count > 0 ? Loc.T("Bu dosyalar zaten kuyrukta.") : Loc.T("Eklenebilecek video ya da ses dosyası bulunamadı."), BannerKind.Info);
            return added;
        }
        if (FFmpegMissing) return added;
        await Task.WhenAll(added.Select(AnalyzeAsync));

        if (IsRunning)
        {
            var ready = added.Where(j => j.Job.CanStart && j.Job.Media is not null).ToList();
            if (ready.Count > 0)
            {
                _nav.ShowBanner(ready.Count == 1 ? Loc.T("Dosya çalışan kuyruğa eklendi.") : Loc.T("{0} dosya çalışan kuyruğa eklendi.", ready.Count), BannerKind.Info);
                _ = StartJobsAsync(ready, quiet: true);
            }
        }
        return added;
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
            if (ReferenceEquals(vm, Lead)) BuildQualityLevels();
            if (ReferenceEquals(vm, EditLead)) Editor.Refresh();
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
        SelectedJob = rows.Count > 0 ? rows[0] : null;
        ReselectRequested?.Invoke(rows);
        NotifySelection();
        OnPropertyChanged(nameof(IsMergedSelected));
    }

    /// <summary>Birden çok dosyayı baştan birleştirilmiş tek bir iş olarak ekler (geçmişten yeniden ekleme).</summary>
    public async Task<JobViewModel?> AddMergedAsync(IReadOnlyList<string> parts, Preset? preset = null)
    {
        if (parts.FirstOrDefault(p => !File.Exists(p)) is { } missing)
        {
            _nav.ShowBanner(Loc.T("Birleştirilecek dosya artık yerinde değil: ") + Path.GetFileName(missing), BannerKind.Warning);
            return null;
        }
        var vm = Add(new ConversionJob(parts, preset ?? _services.Presets.Default(_services.Settings.DefaultPresetId)));
        SelectedJob ??= vm;
        if (!FFmpegMissing) await AnalyzeAsync(vm);
        return vm;
    }

    /// <summary>Geçmişteki bir işi yeniden kuyruğa ekler; birleştirilmiş iş bütün parçalarıyla geri gelir.</summary>
    public Task RequeueAsync(HistoryEntry entry) =>
        entry.Parts is { Count: > 1 } parts ? AddMergedAsync(parts) : AddPathsAsync([entry.SourcePath]);

    // ------------------------------------------------------------ hızlı ayarlar

    public Preset? SelectedPreset
    {
        // Hedeflerin hepsi aynı ön ayardaysa o; farklıysa boş (açılır liste "karışık" der).
        get => EditTargets.Select(j => j.Job.Preset).Distinct().Take(2).ToList() is [var only] ? only : null;
        set
        {
            if (value is null) return;
            var targets = EditTargets.ToList();
            // Liste, kaynaktan gelen değeri geri yazarsa dosyaların elle yapılmış ayarları silinmesin.
            if (targets.All(j => ReferenceEquals(j.Job.Preset, value) && !j.Job.IsCustomized)) return;
            var blocked = 0;
            foreach (var j in targets)
            {
                if (!j.CanEdit) { blocked++; continue; }
                j.Job.ApplyPreset(value);
                j.MarkEdited();
                j.Job.IsCustomized = false;
                j.Refresh();
            }
            if (blocked > 0) _nav.ShowBanner(Loc.T("Dönüştürülmekte olan dosyanın ön ayarı değiştirilemez."), BannerKind.Info);
            OnPropertyChanged();
            BuildQualityLevels();
            Editor.Refresh();
            ScheduleSave();
        }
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

    /// <summary>Hedef dosyalar farklı ön ayarlar kullanıyor: kalite kartları yerine bunu söyleyen bir not gösterilir.</summary>
    public bool IsMixedPresets => !IsEmpty && SelectedPreset is null;

    public bool ShowQuality => !IsMixedPresets && Lead?.Job is { } j
        && j.Settings.Video.RateControl == RateControl.ConstantQuality
        && j.Settings.Video.Codec is VideoCodec.H264 or VideoCodec.Hevc or VideoCodec.Av1 or VideoCodec.Vp9
        && !EncodeSettings.IsAudioOnly(j.Settings.Container);

    /// <summary>Kaliteyi program kendisi belirliyorsa (hedef boyut, hedef kalite) kalite kartları yerine bir açıklama gösterilir.</summary>
    public bool ShowTargetSizeNote => TargetSizeNote.Length > 0;
    public string TargetSizeNote => IsMixedPresets ? "" : Lead?.Job.Settings switch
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
        OnPropertyChanged(nameof(IsMixedPresets));
        OnPropertyChanged(nameof(ShowQuality));
        OnPropertyChanged(nameof(ShowTargetSizeNote));
        OnPropertyChanged(nameof(TargetSizeNote));
        var job = Lead?.Job;
        if (job is null || !ShowQuality) { QualityLevels = []; return; }

        var scale = QualityScale(job.Settings.Video.Codec);
        var levels = new List<QualityLevel>();
        for (var i = 0; i < 4; i++)
        {
            var size = "";
            // Karttaki boyut tek dosya içindir; birden çok dosyada toplam, altındaki "Dosya boyutu"nda yazar.
            if (job.Media is { } m && EditTargets.Take(2).Count() == 1)
            {
                var s = Core.Transcoding.SettingsNormalizer.Normalize(job.Settings, m).Settings;
                s.Video.Quality = scale[i];
                size = "≈ " + Format.Bytes(Core.Transcoding.TargetSizeCalculator.EstimateBytes(s, m));
            }
            levels.Add(new QualityLevel(LevelNames[i].Name, LevelNames[i].Hint, scale[i]) { SizeText = size });
        }
        _buildingLevels = true;
        QualityLevels = levels;
        SelectedQuality = levels.OrderBy(l => Math.Abs(l.Value - job.Settings.Video.Quality)).First();
        _buildingLevels = false;
    }

    partial void OnSelectedQualityChanged(QualityLevel? value)
    {
        if (_buildingLevels || value is null) return;
        foreach (var j in EditTargets.Where(j => j.CanEdit))
        {
            j.Job.Settings.Video.Quality = value.Value;
            j.MarkEdited();
        }
        Editor.Refresh();
        ScheduleSave();
    }

    [RelayCommand]
    private void OpenSettings()
    {
        if (SelectedJob is not { } vm) return;
        if (!vm.CanEdit)
        {
            _nav.ShowBanner(Loc.T("Dönüştürülmekte olan dosyanın ayarları değiştirilemez. Önce durdurun ya da bitmesini bekleyin."), BannerKind.Info);
            return;
        }
        var page = new SettingsViewModel(_services, _nav, Loc.T("{0} için ayarlar", vm.FileName),
            Loc.T("Ön ayar: {0} · değişiklikler yalnızca bu dosyaya uygulanır", vm.Job.Preset.Name),
            () => vm.Job.Settings, vm.Job.Media,
            () => { if (vm.CanEdit) vm.MarkEdited(); ScheduleSave(); },
            Jobs.ToList());
        _nav.Navigate(page);
    }

    /// <summary>Seçili dosyanın şimdiki ayarlarla nasıl görüneceğini gösteren sayfayı açar ve ilk önizlemeyi başlatır.</summary>
    [RelayCommand]
    private void OpenPreview()
    {
        if (SelectedJob is not { } vm) return;
        if (vm.Job.Media is null)
        {
            _nav.ShowBanner(Loc.T("Önizleme için dosyanın analiz edilmiş olması gerekir."), BannerKind.Info);
            return;
        }
        var page = new PreviewViewModel(_services, _nav, vm);
        _nav.Navigate(page);
        _ = page.RenderAsync();
    }

    [RelayCommand]
    private async Task CopyDetails()
    {
        if (SelectedJob is not { HasDetails: true } vm) return;
        // Pano o anda başka bir uygulamada açıksa Windows reddeder; kullanıcı yeniden deneyebilir.
        if (await Ui.CopyAsync(vm.DetailsText)) _nav.ShowBanner(Loc.T("Medya ayrıntıları panoya kopyalandı."), BannerKind.Success);
        else _nav.ShowBanner(Loc.T("Pano şu anda kullanılamıyor; yeniden deneyin."), BannerKind.Warning);
    }

    // ------------------------------------------------------------ çalıştırma

    [RelayCommand]
    private Task Start() => StartJobsAsync(Jobs);

    /// <summary>Yalnızca seçili dosyaları dönüştürür. Bitmiş ya da sorunlu olanlar baştan başlar.</summary>
    [RelayCommand]
    private Task StartSelected()
    {
        var targets = Targets.ToList();
        foreach (var j in targets.Where(j => j.Job.Status is JobStatus.Completed or JobStatus.Skipped && j.Job.Media is not null))
        {
            j.Job.ResetForRun();
            j.Job.Status = JobStatus.Ready;
        }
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

    /// <summary>Satırdaki × düğmesi: seçime bakmadan yalnızca o dosyayı kaldırır.</summary>
    [RelayCommand]
    private void RemoveJob(JobViewModel job)
    {
        if (job.Job.IsActive) _services.Engine.CancelJob(job.Job);
        Jobs.Remove(job);
        if (_selection.Remove(job)) NotifySelection();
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
        if (SelectedJob is not null && !Jobs.Contains(SelectedJob)) ClearSelection();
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
    private void OpenOutput()
    {
        var path = SelectedJob?.Job.OutputPath;
        if (path is null) return;
        if (File.Exists(path)) Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        else if (Path.GetDirectoryName(path) is { } dir && Directory.Exists(dir)) Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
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
            j.Job.ResetForRun();
            j.Job.Status = j.Job.Media is null ? JobStatus.Failed : JobStatus.Ready;
        }
    }

    // ------------------------------------------------------------ kalıcılık

    /// <param name="Parts">Birleştirilmiş işte bütün parçalar; tek dosyada null (eski kayıtlarda da yoktur).</param>
    private sealed record SavedJob(string SourcePath, string? SourceRoot, string PresetId, EncodeSettings Settings, bool IsCustomized, List<string>? Parts = null);

    public void SaveQueue()
    {
        // Bitenler Geçmiş'te durur; yarım kalan, bekleyen ve sorunlu olanlar bir sonraki açılışta geri gelir.
        var items = Jobs.Where(j => j.Job.Status is not (JobStatus.Completed or JobStatus.Skipped))
                        .Select(j => new SavedJob(j.SourcePath, j.Job.SourceRoot, j.Job.Preset.Id, j.Job.Settings, j.Job.IsCustomized,
                            j.Job.IsMerged ? j.Job.Parts.ToList() : null))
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
                var job = i.Parts is { Count: > 1 } parts ? new ConversionJob(parts, preset) : new ConversionJob(i.SourcePath, preset, i.SourceRoot);
                job.Settings = i.Settings ?? preset.Settings.Clone();
                job.IsCustomized = i.IsCustomized;
                restored.Add(Add(job));
            }
        }
        finally { _restoring = false; }
        if (restored.Count == 0) return;
        if (!FFmpegMissing) await Task.WhenAll(restored.Select(AnalyzeAsync));
    }

    public void ReloadPresets()
    {
        Presets.Clear();
        foreach (var p in _services.Presets.All) Presets.Add(p);
        OnPropertyChanged(nameof(SelectedPreset));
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
