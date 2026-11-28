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
using Microsoft.Win32;

namespace FFmpegBatchGui.App.ViewModels;

public sealed record QualityLevel(string Name, string Hint, int Value)
{
    public string SizeText { get; init; } = "";
}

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
            new("all", "Tümü"), new("run", "Dönüştürülüyor"), new("queued", "Sırada"),
            new("done", "Bitti"), new("err", "Sorunlu")
        ];
        _selectedFilter = Filters[0];
        Presets = new ObservableCollection<Preset>(services.Presets.All);
        Jobs.CollectionChanged += (_, _) =>
        {
            // Motor sıradaki işi seçerken listedeki yeri okur
            for (var i = 0; i < Jobs.Count; i++) Jobs[i].Job.QueuePosition = i;
            UpdateCounts();
            OnPropertyChanged(nameof(IsEmpty));
            ScheduleSave();
        };
        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); TrySaveQueue(); };
        services.Engine.JobFinished += _ => Application.Current?.Dispatcher.BeginInvoke(UpdateCounts);
        services.EncodersChanged += () => Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            foreach (var j in Jobs) j.Refresh();
            OnPropertyChanged(nameof(HardwareSummary));
            OnPropertyChanged(nameof(FFmpegMissing));
        });

        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        timer.Tick += (_, _) => RefreshTotals();
        timer.Start();
    }

    public ObservableCollection<JobViewModel> Jobs { get; } = [];
    public ICollectionView View { get; }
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
    [ObservableProperty] private bool _showCommand;
    [ObservableProperty] private string _summaryText = "Dosya ekleyerek başlayın.";
    [ObservableProperty] private double _overallProgress;
    [ObservableProperty] private string _runningPill = "";
    [ObservableProperty] private int _gpuParallel;
    [ObservableProperty] private int _cpuParallel;
    [ObservableProperty] private IReadOnlyList<QualityLevel> _qualityLevels = [];
    [ObservableProperty] private QualityLevel? _selectedQuality;

    public string SearchPlaceholder => "Kuyrukta ara";
    public bool HasSelection => SelectedJob is not null;
    public string SelectionText => _selection.Count > 1 ? $"{_selection.Count} dosya seçili" : "Seçili dosya";

    public event Action<BatchSummary>? QueueCompleted;
    /// <summary>Satırlar taşındıktan sonra görünümün çoklu seçimi geri kurması için.</summary>
    public event Action<IReadOnlyList<JobViewModel>>? ReselectRequested;

    partial void OnSelectedFilterChanged(FilterOption value) => View.Refresh();
    partial void OnSearchTextChanged(string value) => View.Refresh();

    partial void OnSelectedJobChanged(JobViewModel? value)
    {
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(SelectedPreset));
        BuildQualityLevels();
    }

    public void SetSelection(IEnumerable<JobViewModel> selection)
    {
        _selection = selection.ToList();
        OnPropertyChanged(nameof(SelectionText));
    }

    private IEnumerable<JobViewModel> Targets => _selection.Count > 0 ? _selection : SelectedJob is null ? [] : [SelectedJob];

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
            View.Refresh();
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
            SummaryText = $"{Jobs.Count} dosya · {running} tanesi aynı anda dönüştürülüyor" + (remaining is { } r ? $" · yaklaşık {Format.Duration(r)} kaldı" : "");
            RunningPill = IsPaused ? "Duraklatıldı" : $"{running} iş sürüyor · %{OverallProgress * 100:0}";
        }
        else
        {
            OverallProgress = 0;
            RunningPill = "";
            var done = Jobs.Count(j => j.Job.Status == JobStatus.Completed);
            SummaryText = Jobs.Count == 0
                ? "Dosya ekleyerek başlayın."
                : $"{Jobs.Count} dosya · {pending} tanesi başlatılmayı bekliyor" + (done > 0 ? $" · {done} tanesi bitti" : "");
        }
        UpdateCounts();
    }

    // ------------------------------------------------------------ ekleme

    [RelayCommand]
    private async Task AddFiles()
    {
        var dlg = new OpenFileDialog
        {
            Multiselect = true,
            Title = "Dönüştürülecek dosyaları seçin",
            Filter = "Video ve ses|" + string.Join(';', MediaProbe.MediaExtensions.Select(e => "*" + e)) + "|Tüm dosyalar|*.*"
        };
        if (dlg.ShowDialog() == true) await AddPathsAsync(dlg.FileNames);
    }

    [RelayCommand]
    private async Task AddFolder()
    {
        var dlg = new OpenFolderDialog { Title = "Klasör seçin (alt klasörler de taranır)", Multiselect = true };
        if (dlg.ShowDialog() == true) await AddPathsAsync(dlg.FolderNames);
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
                _nav.ShowBanner(found.Count > 0 ? "Bu dosyalar zaten kuyrukta." : "Eklenebilecek video ya da ses dosyası bulunamadı.", BannerKind.Info);
            return added;
        }
        SelectedJob ??= added[0];
        if (FFmpegMissing) return added;
        await Task.WhenAll(added.Select(AnalyzeAsync));

        if (IsRunning)
        {
            var ready = added.Where(j => j.Job.CanStart && j.Job.Media is not null).ToList();
            if (ready.Count > 0)
            {
                _nav.ShowBanner(ready.Count == 1 ? "Dosya çalışan kuyruğa eklendi." : $"{ready.Count} dosya çalışan kuyruğa eklendi.", BannerKind.Info);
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
            var media = await Task.Run(() => _services.Probe.ProbeAsync(vm.SourcePath, CancellationToken.None));
            vm.Job.Media = media;
            vm.Job.Status = JobStatus.Ready;
            vm.Job.ThumbnailPath = await Task.Run(() => _services.Probe.CreateThumbnailAsync(media, _services.Store.ThumbnailCache, CancellationToken.None));
        }
        catch (Exception ex)
        {
            vm.Job.Status = JobStatus.Failed;
            vm.Job.Error = "Dosya okunamadı: " + ex.Message.Split('\n')[0];
            vm.Job.SuggestedFix = "Dosya bozuk olabilir ya da desteklenmeyen bir türde.";
        }
        finally
        {
            _probeGate.Release();
            if (ReferenceEquals(vm, SelectedJob)) BuildQualityLevels();
            UpdateCounts();
        }
    }

    // ------------------------------------------------------------ hızlı ayarlar

    public Preset? SelectedPreset
    {
        get => SelectedJob?.Job.Preset;
        set
        {
            if (value is null) return;
            if (ReferenceEquals(value, SelectedJob?.Job.Preset) && SelectedJob?.Job.IsCustomized == false) return;
            var blocked = 0;
            foreach (var j in Targets)
            {
                if (!j.CanEdit) { blocked++; continue; }
                j.Job.ApplyPreset(value);
                j.MarkEdited();
                j.Job.IsCustomized = false;
                j.Refresh();
            }
            if (blocked > 0) _nav.ShowBanner("Dönüştürülmekte olan dosyanın ön ayarı değiştirilemez.", BannerKind.Info);
            OnPropertyChanged();
            BuildQualityLevels();
            ScheduleSave();
        }
    }

    private static readonly (string Name, string Hint)[] LevelNames =
        [("Küçük dosya", "paylaşmak için"), ("Dengeli", "önerilen"), ("Yüksek", "kurgu ve arşiv"), ("En yüksek", "gözle fark edilmez")];

    private static int[] QualityScale(VideoCodec c) => c switch
    {
        VideoCodec.Hevc => [30, 26, 22, 18],
        VideoCodec.Av1 => [36, 30, 24, 18],
        VideoCodec.Vp9 => [40, 33, 27, 20],
        _ => [28, 23, 19, 16]
    };

    public bool ShowQuality => SelectedJob?.Job is { } j
        && j.Settings.Video.RateControl == RateControl.ConstantQuality
        && j.Settings.Video.Codec is VideoCodec.H264 or VideoCodec.Hevc or VideoCodec.Av1 or VideoCodec.Vp9
        && !EncodeSettings.IsAudioOnly(j.Settings.Container);

    public bool ShowTargetSizeNote => SelectedJob?.Job.Settings.Video.RateControl == RateControl.TargetSize;
    public string TargetSizeNote => SelectedJob?.Job.Settings.Video is { } v ? $"Bu ön ayar hedef boyut kullanıyor: çıktı {Format.Number(v.TargetSizeMb)} MB'ı geçmeyecek şekilde kalite otomatik ayarlanır." : "";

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
        foreach (var j in Targets.Where(j => j.CanEdit))
        {
            j.Job.Settings.Video.Quality = value.Value;
            j.MarkEdited();
        }
        ScheduleSave();
    }

    [RelayCommand]
    private void OpenSettings()
    {
        if (SelectedJob is not { } vm) return;
        if (!vm.CanEdit)
        {
            _nav.ShowBanner("Dönüştürülmekte olan dosyanın ayarları değiştirilemez. Önce durdurun ya da bitmesini bekleyin.", BannerKind.Info);
            return;
        }
        var page = new SettingsViewModel(_services, _nav, $"{vm.FileName} için ayarlar",
            $"Ön ayar: {vm.Job.Preset.Name} · değişiklikler yalnızca bu dosyaya uygulanır",
            () => vm.Job.Settings, vm.Job.Media,
            () => { if (vm.CanEdit) vm.MarkEdited(); ScheduleSave(); },
            Jobs.ToList());
        _nav.Navigate(page);
    }

    [RelayCommand] private void ToggleCommand() => ShowCommand = !ShowCommand;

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
            if (!quiet) _nav.ShowBanner("FFmpeg bulunamadı. Ayarlar ekranından FFmpeg klasörünü seçin.", BannerKind.Warning);
            return;
        }
        var jobs = rows.Select(j => j.Job).Where(j => j.CanStart && j.Media is not null).ToList();
        if (jobs.Count == 0)
        {
            if (!quiet) _nav.ShowBanner(IsRunning ? "Seçilen dosyalar zaten sırada ya da dönüştürülüyor." : "Başlatılacak dosya yok.", BannerKind.Info);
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
            _nav.ShowBanner("Kuyruk başlatılamadı: " + ex.Message, BannerKind.Warning);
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
        OnPropertyChanged(nameof(SelectionText));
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
            _nav.ShowBanner("Düzeltme uygulandı; dosya yeniden sıraya alındı.", BannerKind.Success);
        else
            _nav.ShowBanner("Düzeltme uygulandı; dosya yeniden başlatılmaya hazır.", BannerKind.Success);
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

    private sealed record SavedJob(string SourcePath, string? SourceRoot, string PresetId, EncodeSettings Settings, bool IsCustomized);

    public void SaveQueue()
    {
        // Bitenler Geçmiş'te durur; yarım kalan, bekleyen ve sorunlu olanlar bir sonraki açılışta geri gelir.
        var items = Jobs.Where(j => j.Job.Status is not (JobStatus.Completed or JobStatus.Skipped))
                        .Select(j => new SavedJob(j.SourcePath, j.Job.SourceRoot, j.Job.Preset.Id, j.Job.Settings, j.Job.IsCustomized))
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
                var job = new ConversionJob(i.SourcePath, preset, i.SourceRoot) { Settings = i.Settings ?? preset.Settings.Clone(), IsCustomized = i.IsCustomized };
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
