using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FFmpegBatchGui.App.Infrastructure;
using FFmpegBatchGui.App.Services;
using FFmpegBatchGui.Core.Models;
using FFmpegBatchGui.Core.Output;
using FFmpegBatchGui.Core.Transcoding;
using Microsoft.Win32;

namespace FFmpegBatchGui.App.ViewModels;

public sealed record PathPreview(string Source, string Output);
public sealed record TokenChoice(string Token, string Hint);

public sealed partial class WatchRuleViewModel : ObservableObject
{
    private readonly Action _onChanged;
    private readonly Func<Preset> _defaultPreset;
    private bool _refreshingPreset;

    /// <param name="presets">Bütün kuralların paylaştığı canlı liste (<see cref="ExportViewModel.ReloadPresets"/>).</param>
    /// <param name="defaultPreset">Kuralın ön ayarı silinmişse kullanılacak olan.</param>
    public WatchRuleViewModel(WatchFolderRule rule, ObservableCollection<Preset> presets, Func<Preset> defaultPreset, Action onChanged)
    {
        Rule = rule;
        Presets = presets;
        _defaultPreset = defaultPreset;
        _onChanged = onChanged;
        _preset = CurrentPreset;
        _enabled = rule.Enabled;
    }

    private Preset CurrentPreset => Presets.FirstOrDefault(p => p.Id == Rule.PresetId) ?? _defaultPreset();

    /// <summary>
    /// Ön ayar listesi değiştikten sonra kutuyu kurala uydurur. Kuralın ön ayarı silindiyse, gelen dosyalara uygulanacak
    /// olan varsayılan görünür; kuralın kendisi değiştirilmez ki silme geri alınınca eski seçim geri gelsin.
    /// </summary>
    public void RefreshPreset()
    {
        _refreshingPreset = true;
        try { Preset = CurrentPreset; }
        finally { _refreshingPreset = false; }
    }

    public WatchFolderRule Rule { get; }
    public ObservableCollection<Preset> Presets { get; }
    public string Folder => Rule.Folder;
    public string OutputText => string.IsNullOrWhiteSpace(Rule.OutputFolder) ? Loc.T("genel dışa aktarma ayarı") : Rule.OutputFolder;

    public bool HasOutputFolder => !string.IsNullOrWhiteSpace(Rule.OutputFolder);

    /// <summary>Boş: genel dışa aktarma ayarı kullanılır.</summary>
    public string OutputFolder
    {
        get => Rule.OutputFolder;
        set
        {
            if (value == Rule.OutputFolder) return;
            Rule.OutputFolder = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasOutputFolder));
            OnPropertyChanged(nameof(OutputText));
            _onChanged();
        }
    }

    [RelayCommand]
    private void BrowseOutput()
    {
        var dlg = new OpenFolderDialog { Title = Loc.T("Bu klasörden gelen dosyaların çıktı klasörünü seçin") };
        if (dlg.ShowDialog() == true) OutputFolder = dlg.FolderName;
    }

    [RelayCommand] private void ClearOutput() => OutputFolder = "";

    [ObservableProperty] private Preset? _preset;
    [ObservableProperty] private bool _enabled;

    partial void OnPresetChanged(Preset? value)
    {
        // Seçili ön ayar listeden çıkınca açılır kutu null yazar; bu bir seçim değildir.
        if (value is null || _refreshingPreset) return;
        Rule.PresetId = value.Id;
        _onChanged();
    }

    partial void OnEnabledChanged(bool value) { Rule.Enabled = value; _onChanged(); }
}

/// <summary>Kuyruğun tamamı için dışa aktarma ve toplu işlem ayarları, canlı yol önizlemesiyle.</summary>
public sealed partial class ExportViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly INavigator _nav;
    private readonly Func<IReadOnlyList<JobViewModel>> _jobs;
    private readonly ObservableCollection<Preset> _presets;
    private static readonly string DefaultTemplate = Loc.IsTurkish ? "{ad}_{önayar}" : "{name}_{preset}";

    public ExportViewModel(AppServices services, INavigator nav, Func<IReadOnlyList<JobViewModel>> jobs)
    {
        _services = services;
        _nav = nav;
        _jobs = jobs;
        _presets = new ObservableCollection<Preset>(services.Presets.All);
        foreach (var r in services.Settings.WatchFolders) WatchRules.Add(NewWatchRule(r));
    }

    private WatchRuleViewModel NewWatchRule(WatchFolderRule rule) =>
        new(rule, _presets, () => _services.Presets.Default(_services.Settings.DefaultPresetId), ApplyWatchSilent);

    /// <summary>Ön ayar eklendi, silindi ya da adı değişti: izlenen klasörlerin listeleri de güncellenir.</summary>
    public void ReloadPresets()
    {
        Grouping.Sync(_presets, _services.Presets.All, CollectionViewSource.GetDefaultView(_presets));
        foreach (var rule in WatchRules) rule.RefreshPreset();
    }

    public BatchOptions O => _services.Settings.Batch;

    public IReadOnlyList<OptionItem> DestinationOptions { get; } =
    [
        new(Loc.T("Kaynağın yanına"), DestinationMode.BesideSource, Loc.T("Her dosyanın kendi klasöründe alt klasör")),
        new(Loc.T("Tek bir klasöre"), DestinationMode.SingleFolder, Loc.T("Hepsi aynı yere; alt klasörler düzleştirilir")),
        new(Loc.T("Klasör yapısını koru"), DestinationMode.MirrorStructure, Loc.T("Eklenen klasörün iç düzeni hedefte aynen kurulur")),
        new(Loc.T("Orijinalin yerine"), DestinationMode.ReplaceSource, Loc.T("Çıktı kaynağın adını ve yerini alır; arşivi yerinde küçültmek için"))
    ];
    public IReadOnlyList<OptionItem> ConflictOptions { get; } =
        [new(Loc.T("Numara ekle (_2)"), ConflictPolicy.AddNumber), new(Loc.T("Üzerine yaz"), ConflictPolicy.Overwrite), new(Loc.T("Atla"), ConflictPolicy.Skip)];
    public IReadOnlyList<OptionItem> OrderOptions { get; } =
        [new(Loc.T("Eklendiği sıra"), QueueOrder.AsAdded), new(Loc.T("Kısa olan önce"), QueueOrder.ShortestFirst), new(Loc.T("Küçük olan önce"), QueueOrder.SmallestFirst)];
    public IReadOnlyList<OptionItem> ErrorOptions { get; } =
        [new(Loc.T("Atla, devam et"), ErrorPolicy.SkipAndContinue), new(Loc.T("1 kez yeniden dene"), ErrorPolicy.RetryOnce), new(Loc.T("Kuyruğu durdur"), ErrorPolicy.StopQueue)];
    public IReadOnlyList<OptionItem> SourceOptions { get; } =
        [new(Loc.T("Olduğu gibi bırak"), SourceAction.Keep), new(Loc.T("Arşiv klasörüne taşı"), SourceAction.MoveToArchive), new(Loc.T("Geri Dönüşüm Kutusu’na gönder"), SourceAction.RecycleBin)];
    public IReadOnlyList<OptionItem> PowerOptions { get; } =
        [new(Loc.T("Hiçbir şey yapma"), PowerAction.None), new(Loc.T("Uyku moduna al"), PowerAction.Sleep), new(Loc.T("Kapat (60 sn sonra)"), PowerAction.Shutdown)];
    public IReadOnlyList<OptionItem> PriorityOptions { get; } =
        [new(Loc.T("Düşük (bilgisayar rahat kullanılır)"), ProcessPriorityMode.Low), new("Normal", ProcessPriorityMode.Normal)];
    /// <summary>Ad şablonuna eklenebilecek etiketler ve açıklamaları. Her iki dildeki adlar da tanınır.</summary>
    public IReadOnlyList<TokenChoice> Tokens { get; } =
    [
        new(Loc.IsTurkish ? "{ad}" : "{name}", Loc.T("Kaynak dosya adı (ör. Tatil)")),
        new(Loc.IsTurkish ? "{önayar}" : "{preset}", Loc.T("Ön ayar etiketi (ör. youtube)")),
        new("{codec}", Loc.T("Video ya da ses codec'i (ör. av1)")),
        new(Loc.IsTurkish ? "{çözünürlük}" : "{resolution}", Loc.T("Çıktı yüksekliği (ör. 1080p)")),
        new(Loc.IsTurkish ? "{tarih}" : "{date}", Loc.T("Bugünün tarihi (ör. 2026-12-21)")),
        new(Loc.IsTurkish ? "{sayaç:000}" : "{counter:000}", Loc.T("Üç haneli sıra numarası (001, 002…)"))
    ];

    private static OptionItem Pick(IReadOnlyList<OptionItem> options, object value) => options.First(o => Equals(o.Value, value));

    public OptionItem SelectedDestination
    {
        get => Pick(DestinationOptions, O.Destination);
        set { O.Destination = (DestinationMode)value.Value!; Changed(); }
    }

    // ---- arşiv küçültme
    public IReadOnlyList<OptionItem> SavingOptions { get; } = [new("%5", 5), new("%10", 10), new("%20", 20), new("%30", 30), new("%50", 50)];
    public OptionItem SelectedSaving
    {
        // Elle düzenlenmiş bir ayar dosyasındaki ara değer en yakın seçenekle gösterilir.
        get => SavingOptions.MinBy(o => Math.Abs((int)o.Value! - O.MinSavingPercent))!;
        set { O.MinSavingPercent = (int)value.Value!; Changed(); }
    }
    public bool KeepOnlyIfSmaller { get => O.KeepOnlyIfSmaller; set { O.KeepOnlyIfSmaller = value; Changed(); } }
    public bool SkipEfficientSources { get => O.SkipEfficientSources; set { O.SkipEfficientSources = value; Changed(); } }
    public OptionItem SelectedConflict { get => Pick(ConflictOptions, O.Conflict); set { O.Conflict = (ConflictPolicy)value.Value!; Changed(); } }
    public OptionItem SelectedOrder { get => Pick(OrderOptions, O.Order); set { O.Order = (QueueOrder)value.Value!; Changed(); } }
    public OptionItem SelectedError { get => Pick(ErrorOptions, O.OnError); set { O.OnError = (ErrorPolicy)value.Value!; Changed(); } }
    public OptionItem SelectedSource { get => Pick(SourceOptions, O.Source); set { O.Source = (SourceAction)value.Value!; Changed(); OnPropertyChanged(nameof(NeedsArchive)); } }
    public OptionItem SelectedPower { get => Pick(PowerOptions, O.Power); set { O.Power = (PowerAction)value.Value!; Changed(); } }
    public OptionItem SelectedPriority { get => Pick(PriorityOptions, O.Priority); set { O.Priority = (ProcessPriorityMode)value.Value!; Changed(); } }

    public bool NeedsRoot => O.Destination is DestinationMode.SingleFolder or DestinationMode.MirrorStructure;
    public bool NeedsBesideFolder => O.Destination == DestinationMode.BesideSource;
    /// <summary>Çıktı kaynağın adını alıyor: klasör, alt klasör ve ad şablonu ayarları kullanılmaz.</summary>
    public bool IsReplace => O.Destination == DestinationMode.ReplaceSource;
    public bool UsesNaming => !IsReplace;
    public bool NeedsArchive => O.Source == SourceAction.MoveToArchive;
    public bool IsCustomTemplate => !string.Equals(O.NameTemplate.Trim(), DefaultTemplate, StringComparison.Ordinal);

    public string ReplaceOriginalsHint => O.Source switch
    {
        SourceAction.RecycleBin => Loc.T("Şu anki “Orijinaller” seçimi: Geri Dönüşüm Kutusu’na gönder. Çıktı doğrulandıktan sonra orijinal Geri Dönüşüm Kutusu’na taşınır."),
        SourceAction.MoveToArchive => Loc.T("Şu anki “Orijinaller” seçimi: Arşiv klasörüne taşı. Çıktı doğrulandıktan sonra orijinal arşiv klasörüne alınır."),
        _ => Loc.T("Şu anki “Orijinaller” seçimi: Olduğu gibi bırak. Orijinal silinmez, aynı klasörde “ad.orijinal.uzantı” adıyla saklanır.")
    };

    public string SummaryArchiveNote
    {
        get
        {
            var parts = new List<string>();
            if (O.KeepOnlyIfSmaller) parts.Add(Loc.T("En az %{0} kazanç", O.MinSavingPercent));
            if (O.SkipEfficientSources) parts.Add(Loc.T("Verimli kaynak atlanır"));
            return string.Join(" · ", parts);
        }
    }
    public bool HasSummaryArchive => SummaryArchiveNote.Length > 0;

    public string SummaryOriginalsNote => O.Source switch
    {
        SourceAction.RecycleBin => Loc.T("Orijinaller: Geri Dönüşüm Kutusu’na gönder"),
        SourceAction.MoveToArchive => Loc.T("Orijinaller: Arşiv klasörüne taşı"),
        _ => IsReplace ? Loc.T("Orijinaller: “ad.orijinal” olarak saklanır") : ""
    };
    public bool HasSummaryOriginals => SummaryOriginalsNote.Length > 0;

    public string SummaryPowerWarning => O.Power switch
    {
        PowerAction.Shutdown => Loc.T("Bitince bilgisayar kapatılacak (60 sn sonra)."),
        PowerAction.Sleep => Loc.T("Bitince bilgisayar uyku moduna alınacak."),
        _ => ""
    };
    public bool HasPowerWarning => SummaryPowerWarning.Length > 0;

    public bool HasWatchRules => WatchRules.Count > 0;
    public string WatchStatusText
    {
        get
        {
            var active = WatchRules.Count(r => r.Enabled);
            return active == 0 ? Loc.T("İzleme kapalı") : Loc.T("{0} klasör izleniyor", active);
        }
    }

    public string OutputRoot { get => O.OutputRoot; set { O.OutputRoot = value; Changed(); } }
    public string BesideFolder { get => O.BesideSourceFolderName; set { O.BesideSourceFolderName = value; Changed(); } }
    public string NameTemplate { get => O.NameTemplate; set { O.NameTemplate = value; Changed(); } }
    public string ArchiveFolder { get => O.ArchiveFolder; set { O.ArchiveFolder = value; Changed(); } }
    public bool PresetSubfolder { get => O.PresetSubfolder; set { O.PresetSubfolder = value; Changed(); } }
    public bool Transliterate { get => O.TransliterateTurkish; set { O.TransliterateTurkish = value; Changed(); } }
    public bool Underscore { get => O.SpacesToUnderscore; set { O.SpacesToUnderscore = value; Changed(); } }
    public bool CheckDisk { get => O.CheckDiskSpace; set { O.CheckDiskSpace = value; Changed(); } }
    public bool Verify { get => O.Verify; set { O.Verify = value; Changed(); } }
    public bool PreserveDates { get => O.PreserveFileDates; set { O.PreserveFileDates = value; Changed(); } }
    public bool Notify { get => O.Notify; set { O.Notify = value; Changed(); } }
    public bool OpenFolder { get => O.OpenOutputFolder; set { O.OpenOutputFolder = value; Changed(); } }
    public bool WriteReport { get => O.WriteReport; set { O.WriteReport = value; Changed(); } }
    public int GpuParallel { get => O.GpuParallel; set { O.GpuParallel = Math.Clamp(value, 1, 8); Changed(); } }
    public int CpuParallel { get => O.CpuParallel; set { O.CpuParallel = Math.Clamp(value, 1, 8); Changed(); } }

    public ObservableCollection<PathPreview> Preview { get; } = [];
    public ObservableCollection<WatchRuleViewModel> WatchRules { get; } = [];
    [ObservableProperty] private string _previewSubtitle = Loc.T("Kuyruktaki ilk 3 dosya");
    [ObservableProperty] private string _summaryFiles = "";
    [ObservableProperty] private string _summarySpace = "";
    [ObservableProperty] private string _summaryDrive = "";
    [ObservableProperty] private bool _spaceOk = true;

    private void Changed()
    {
        OnPropertyChanged(string.Empty);
        RefreshPreview();
        _services.SaveSettings();
    }

    public void RefreshPreview()
    {
        Preview.Clear();
        var jobs = _jobs();
        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var j in jobs.Take(3))
        {
            var s = SettingsNormalizer.Normalize(j.Job.Settings, j.Job.Media).Settings;
            var output = OutputPathResolver.Resolve(new OutputRequest
            {
                SourcePath = j.SourcePath,
                SourceRoot = j.Job.SourceRoot,
                Preset = j.Job.Preset,
                Settings = s,
                Media = j.Job.Media,
                OtherParts = j.Job.IsMerged ? j.Job.Parts.Skip(1).ToList() : [],
                Counter = j.Job.ListNumber
            }, O.ForJob(j.Job), reserved: reserved);
            Preview.Add(new PathPreview(j.SourcePath, output ?? Loc.T("(atlanacak: aynı adlı dosya var)")));
        }
        if (Preview.Count == 0)
        {
            PreviewSubtitle = Loc.T("Örnek dosya (kuyruk boş)");
            const string samplePath = @"C:\Videolar\Drone\Tatil Klip 01.mov";
            var preset = _services.Presets.Default(_services.Settings.DefaultPresetId);
            var sampleSettings = SettingsNormalizer.Normalize(preset.Settings, null).Settings;
            var sampleMedia = new MediaInfo
            {
                Path = samplePath,
                Video = [new VideoStreamInfo { Codec = "h264", Width = 1920, Height = 1080 }]
            };
            string resolved;
            try
            {
                resolved = OutputPathResolver.Resolve(new OutputRequest
                {
                    SourcePath = samplePath,
                    SourceRoot = @"C:\Videolar",
                    Preset = preset,
                    Settings = sampleSettings,
                    Media = sampleMedia,
                    Counter = 1
                }, O, exists: _ => false) ?? samplePath;
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
            {
                resolved = Loc.T("Kuyruğa dosya ekleyince gerçek çıktı yolları burada görünür.");
            }
            Preview.Add(new PathPreview(samplePath, resolved));
        }
        else
        {
            PreviewSubtitle = Loc.T("Kuyruktaki ilk 3 dosya");
        }

        var pending = jobs.Where(j => j.Job.CanStart && j.Job.Media is not null).ToList();
        var failed = jobs.Count(j => j.Job.Status == JobStatus.Failed && j.Job.Media is null);
        SummaryFiles = Loc.T("{0} dosya", pending.Count) + (failed > 0 ? Loc.T(" · {0} tanesi okunamadı", failed) : "");
        var needed = pending.Sum(j => j.EstimatedBytes);
        SummarySpace = "≈ " + Format.Bytes(needed);

        try
        {
            var root = NeedsRoot && !string.IsNullOrWhiteSpace(O.OutputRoot) ? O.OutputRoot : pending.FirstOrDefault()?.SourcePath;
            if (root is not null && Path.GetPathRoot(Path.GetFullPath(root)) is { Length: > 0 } drive)
            {
                var info = new DriveInfo(drive);
                SpaceOk = info.AvailableFreeSpace > needed * 1.2;
                SummaryDrive = Loc.T("{0} sürücüsünde {1} boş", info.Name.TrimEnd('\\'), Format.Bytes(info.AvailableFreeSpace));
            }
            else SummaryDrive = "";
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException) { SummaryDrive = ""; }
    }

    [RelayCommand]
    private void BrowseRoot()
    {
        var dlg = new OpenFolderDialog { Title = Loc.T("Hedef klasörü seçin") };
        if (dlg.ShowDialog() == true) OutputRoot = dlg.FolderName;
    }

    [RelayCommand]
    private void BrowseArchive()
    {
        var dlg = new OpenFolderDialog { Title = Loc.T("Arşiv klasörünü seçin") };
        if (dlg.ShowDialog() == true) ArchiveFolder = dlg.FolderName;
    }

    [RelayCommand] private void InsertToken(string token) => NameTemplate = (NameTemplate.TrimEnd('_') + "_" + token).TrimStart('_');
    [RelayCommand] private void ResetTemplate() => NameTemplate = DefaultTemplate;
    [RelayCommand] private void Gpu(string d) => GpuParallel += d == "+" ? 1 : -1;
    [RelayCommand] private void Cpu(string d) => CpuParallel += d == "+" ? 1 : -1;

    [RelayCommand]
    private void AddWatchFolder()
    {
        var dlg = new OpenFolderDialog { Title = Loc.T("İzlenecek klasörü seçin") };
        if (dlg.ShowDialog() != true) return;
        var rule = new WatchFolderRule { Folder = dlg.FolderName, PresetId = _services.Settings.DefaultPresetId };
        _services.Settings.WatchFolders.Add(rule);
        WatchRules.Add(NewWatchRule(rule));
        OnPropertyChanged(nameof(HasWatchRules));
        ApplyWatch();
    }

    [RelayCommand]
    private void RemoveWatchFolder(WatchRuleViewModel? rule)
    {
        if (rule is null) return;
        _services.Settings.WatchFolders.Remove(rule.Rule);
        WatchRules.Remove(rule);
        OnPropertyChanged(nameof(HasWatchRules));
        ApplyWatch();
    }

    private void ApplyWatchSilent()
    {
        _services.Watch.Apply(_services.Settings.WatchFolders);
        _services.SaveSettings();
        OnPropertyChanged(nameof(WatchStatusText));
    }

    [RelayCommand]
    private void ApplyWatch()
    {
        ApplyWatchSilent();
        var active = _services.Settings.WatchFolders.Count(r => r.Enabled);
        _nav.ShowBanner(active == 0 ? Loc.T("Klasör izleme kapalı.") : Loc.T("{0} klasör izleniyor.", active), BannerKind.Success);
    }
}
