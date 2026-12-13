using System.Collections.ObjectModel;
using System.IO;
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

public sealed partial class WatchRuleViewModel : ObservableObject
{
    public WatchRuleViewModel(WatchFolderRule rule, IReadOnlyList<Preset> presets)
    {
        Rule = rule;
        Presets = presets;
        _preset = presets.FirstOrDefault(p => p.Id == rule.PresetId) ?? presets.FirstOrDefault();
        _enabled = rule.Enabled;
    }

    public WatchFolderRule Rule { get; }
    public IReadOnlyList<Preset> Presets { get; }
    public string Folder => Rule.Folder;
    public string OutputText => string.IsNullOrWhiteSpace(Rule.OutputFolder) ? Loc.T("genel dışa aktarma ayarı") : Rule.OutputFolder;

    [ObservableProperty] private Preset? _preset;
    [ObservableProperty] private bool _enabled;

    partial void OnPresetChanged(Preset? value) { if (value is not null) Rule.PresetId = value.Id; }
    partial void OnEnabledChanged(bool value) => Rule.Enabled = value;
}

/// <summary>Kuyruğun tamamı için dışa aktarma ve toplu işlem ayarları, canlı yol önizlemesiyle.</summary>
public sealed partial class ExportViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly INavigator _nav;
    private readonly Func<IReadOnlyList<JobViewModel>> _jobs;

    public ExportViewModel(AppServices services, INavigator nav, Func<IReadOnlyList<JobViewModel>> jobs)
    {
        _services = services;
        _nav = nav;
        _jobs = jobs;
        foreach (var r in services.Settings.WatchFolders) WatchRules.Add(new WatchRuleViewModel(r, services.Presets.All));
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
    /// <summary>Ad şablonuna eklenebilecek etiketler. Her iki dildeki adlar da tanınır; gösterilenler arayüz dilindekilerdir.</summary>
    public IReadOnlyList<string> Tokens { get; } = Loc.IsTurkish
        ? ["{ad}", "{önayar}", "{codec}", "{çözünürlük}", "{tarih}", "{sayaç:000}"]
        : ["{name}", "{preset}", "{codec}", "{resolution}", "{date}", "{counter:000}"];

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
        var counter = 1;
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
                Counter = counter++
            }, O, reserved: reserved);
            Preview.Add(new PathPreview(j.SourcePath, output ?? Loc.T("(atlanacak: aynı adlı dosya var)")));
        }
        if (Preview.Count == 0)
            Preview.Add(new PathPreview(@"C:\Videolar\Drone\Klip.mov", Loc.T("Kuyruğa dosya ekleyince gerçek çıktı yolları burada görünür.")));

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
    [RelayCommand] private void Gpu(string d) => GpuParallel += d == "+" ? 1 : -1;
    [RelayCommand] private void Cpu(string d) => CpuParallel += d == "+" ? 1 : -1;

    [RelayCommand]
    private void AddWatchFolder()
    {
        var dlg = new OpenFolderDialog { Title = Loc.T("İzlenecek klasörü seçin") };
        if (dlg.ShowDialog() != true) return;
        var rule = new WatchFolderRule { Folder = dlg.FolderName, PresetId = _services.Settings.DefaultPresetId };
        _services.Settings.WatchFolders.Add(rule);
        WatchRules.Add(new WatchRuleViewModel(rule, _services.Presets.All));
        ApplyWatch();
    }

    [RelayCommand]
    private void RemoveWatchFolder(WatchRuleViewModel? rule)
    {
        if (rule is null) return;
        _services.Settings.WatchFolders.Remove(rule.Rule);
        WatchRules.Remove(rule);
        ApplyWatch();
    }

    [RelayCommand]
    private void ApplyWatch()
    {
        _services.Watch.Apply(_services.Settings.WatchFolders);
        _services.SaveSettings();
        var active = _services.Settings.WatchFolders.Count(r => r.Enabled);
        _nav.ShowBanner(active == 0 ? Loc.T("Klasör izleme kapalı.") : Loc.T("{0} klasör izleniyor.", active), BannerKind.Success);
    }
}
