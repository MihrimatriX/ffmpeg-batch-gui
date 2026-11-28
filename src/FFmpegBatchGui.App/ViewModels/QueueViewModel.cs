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
    private List<JobViewModel> _selection = [];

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
        Jobs.CollectionChanged += (_, _) => { UpdateCounts(); OnPropertyChanged(nameof(IsEmpty)); };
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

    public async Task AddPathsAsync(IEnumerable<string> paths, Preset? preset = null)
    {
        preset ??= _services.Presets.Default(_services.Settings.DefaultPresetId);
        var existing = new HashSet<string>(Jobs.Select(j => j.SourcePath), StringComparer.OrdinalIgnoreCase);
        var added = new List<JobViewModel>();

        foreach (var path in paths)
        {
            if (Directory.Exists(path))
            {
                IEnumerable<string> files;
                try
                {
                    files = Directory.EnumerateFiles(path, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
                                     .Where(MediaProbe.IsMediaFile)
                                     .Where(f => !f.Contains(".part.", StringComparison.OrdinalIgnoreCase))
                                     .OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase)
                                     .ToList();
                }
                catch (IOException) { continue; }
                foreach (var f in files)
                    if (existing.Add(f)) added.Add(Add(new ConversionJob(f, preset, path)));
            }
            else if (File.Exists(path) && MediaProbe.IsMediaFile(path) && existing.Add(path))
            {
                added.Add(Add(new ConversionJob(path, preset)));
            }
        }

        if (added.Count == 0) return;
        SelectedJob ??= added[0];
        if (FFmpegMissing) return;
        await Task.WhenAll(added.Select(AnalyzeAsync));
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
            foreach (var j in Targets.Where(j => !j.Job.IsFinished && j.Job.Status is not (JobStatus.Running or JobStatus.Paused or JobStatus.Queued)))
            {
                j.Job.ApplyPreset(value);
                j.Refresh();
            }
            OnPropertyChanged();
            BuildQualityLevels();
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
        foreach (var j in Targets.Where(j => !j.Job.IsFinished && j.Job.Status is not (JobStatus.Running or JobStatus.Paused or JobStatus.Queued)))
        {
            j.Job.Settings.Video.Quality = value.Value;
            j.Job.IsCustomized = true;
            j.Refresh();
        }
    }

    [RelayCommand]
    private void OpenSettings()
    {
        if (SelectedJob is not { } vm) return;
        var page = new SettingsViewModel(_services, _nav, $"{vm.FileName} için ayarlar",
            $"Ön ayar: {vm.Job.Preset.Name} · değişiklikler yalnızca bu dosyaya uygulanır",
            () => vm.Job.Settings, vm.Job.Media,
            () => { vm.Job.IsCustomized = true; vm.Refresh(); },
            Jobs.ToList());
        _nav.Navigate(page);
    }

    [RelayCommand] private void ToggleCommand() => ShowCommand = !ShowCommand;

    // ------------------------------------------------------------ çalıştırma

    [RelayCommand]
    private async Task Start()
    {
        if (IsRunning) return;
        if (FFmpegMissing)
        {
            _nav.ShowBanner("FFmpeg bulunamadı. Ayarlar ekranından FFmpeg klasörünü seçin.", BannerKind.Warning);
            return;
        }
        var jobs = Jobs.Select(j => j.Job).Where(j => j.CanStart && j.Media is not null).ToList();
        if (jobs.Count == 0)
        {
            _nav.ShowBanner("Başlatılacak dosya yok.", BannerKind.Info);
            return;
        }

        IsRunning = true;
        IsPaused = false;
        var options = _services.Settings.Batch;
        GpuParallel = options.GpuParallel;
        CpuParallel = options.CpuParallel;
        try
        {
            var summary = await Task.Run(() => _services.Engine.RunAsync(jobs, options));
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
        }
    }

    [RelayCommand]
    private void PauseResume()
    {
        if (!IsRunning) return;
        if (IsPaused) _services.Engine.ResumeAll(); else _services.Engine.PauseAll();
        IsPaused = !IsPaused;
    }

    [RelayCommand] private void Stop() => _services.Engine.CancelAll();

    [RelayCommand]
    private void ChangeParallel(string delta)
    {
        var d = delta == "+" ? 1 : -1;
        _services.Settings.Batch.GpuParallel = Math.Clamp(_services.Settings.Batch.GpuParallel + d, 1, 8);
        GpuParallel = _services.Settings.Batch.GpuParallel;
        _services.Engine.GpuGate.Limit = GpuParallel;
    }

    [RelayCommand]
    private void RemoveSelected()
    {
        foreach (var j in Targets.ToList())
        {
            if (j.Job.Status is JobStatus.Running or JobStatus.Paused or JobStatus.Queued) _services.Engine.CancelJob(j.Job);
            else Jobs.Remove(j);
        }
        SelectedJob = Jobs.FirstOrDefault();
    }

    [RelayCommand]
    private void ClearFinished()
    {
        foreach (var j in Jobs.Where(j => j.Job.Status is JobStatus.Completed or JobStatus.Skipped).ToList()) Jobs.Remove(j);
        SelectedJob ??= Jobs.FirstOrDefault();
    }

    [RelayCommand]
    private void ApplyFix()
    {
        if (SelectedJob?.Job is not { } job || job.SuggestedFix is null) return;
        // Bilinen düzeltmeleri doğrudan uygula; değilse ayarları aç
        if (job.SuggestedFix.Contains("stereo", StringComparison.OrdinalIgnoreCase)) job.Settings.Audio.Channels = 2;
        else if (job.SuggestedFix.Contains("MKV", StringComparison.Ordinal)) job.Settings.Container = Core.Models.Container.Mkv;
        else if (job.SuggestedFix.Contains("işlemci", StringComparison.OrdinalIgnoreCase)) job.Settings.Video.Backend = EncoderBackend.Cpu;
        else { OpenSettings(); return; }
        job.IsCustomized = true;
        job.Error = null;
        job.SuggestedFix = null;
        job.Status = JobStatus.Ready;
        SelectedJob.Refresh();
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
    private void ResetSelected()
    {
        foreach (var j in Targets.Where(j => j.Job.Status is JobStatus.Completed or JobStatus.Failed or JobStatus.Canceled or JobStatus.Skipped))
        {
            j.Job.ResetForRun();
            j.Job.Status = j.Job.Media is null ? JobStatus.Failed : JobStatus.Ready;
        }
    }

    // ------------------------------------------------------------ kalıcılık

    private sealed record SavedJob(string SourcePath, string? SourceRoot, string PresetId, EncodeSettings Settings, bool IsCustomized);

    public void SaveQueue()
    {
        var items = Jobs.Where(j => !j.Job.IsFinished || j.Job.Status == JobStatus.Failed)
                        .Select(j => new SavedJob(j.SourcePath, j.Job.SourceRoot, j.Job.Preset.Id, j.Job.Settings, j.Job.IsCustomized))
                        .ToList();
        _services.Store.Save("queue.json", items);
    }

    public async Task RestoreQueueAsync()
    {
        var items = _services.Store.Load("queue.json", () => new List<SavedJob>());
        var restored = new List<JobViewModel>();
        foreach (var i in items.Where(i => File.Exists(i.SourcePath)))
        {
            var preset = _services.Presets.Find(i.PresetId) ?? _services.Presets.Default(null);
            var job = new ConversionJob(i.SourcePath, preset, i.SourceRoot) { Settings = i.Settings, IsCustomized = i.IsCustomized };
            restored.Add(Add(job));
        }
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
    }
}
