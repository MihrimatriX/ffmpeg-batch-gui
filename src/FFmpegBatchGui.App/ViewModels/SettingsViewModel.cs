using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FFmpegBatchGui.App.Infrastructure;
using FFmpegBatchGui.App.Services;
using FFmpegBatchGui.Core.Models;
using FFmpegBatchGui.Core.Transcoding;

namespace FFmpegBatchGui.App.ViewModels;

public sealed class SettingItemViewModel : ObservableObject
{
    private readonly Func<EncodeSettings> _target;
    public SettingDefinition Def { get; }
    public event Action? Changed;

    public SettingItemViewModel(SettingDefinition def, Func<EncodeSettings> target)
    {
        Def = def;
        _target = target;
        BrowseCommand = new RelayCommand(Browse);
        ClearCommand = new RelayCommand(() => Write(""));
    }

    /// <summary>Dosya türündeki ayarlar için: "Gözat" ve "Kaldır".</summary>
    public IRelayCommand BrowseCommand { get; }
    public IRelayCommand ClearCommand { get; }

    private void Browse()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = Def.FileFilter, CheckFileExists = true, Title = Def.Label };
        var current = TextValue;
        try
        {
            if (current.Length > 0 && System.IO.Path.GetDirectoryName(current) is { Length: > 0 } dir && System.IO.Directory.Exists(dir))
                dialog.InitialDirectory = dir;
        }
        catch (ArgumentException) { /* elle yazılmış bozuk yol */ }
        if (dialog.ShowDialog() == true) Write(dialog.FileName);
    }

    public string Label => Def.Label;
    public string Help => Def.Help;
    public string Flag => Def.Flag;
    public bool IsExpert => Def.Expert;
    public SettingKind Kind => Def.Kind;
    public IReadOnlyList<OptionItem> Options => Def.Options;
    public string Unit => Def.Unit;
    public string Placeholder => Def.Placeholder;
    public double Min => Def.Min;
    public double Max => Def.Max;
    public string LowLabel => Def.LowLabel;
    public string HighLabel => Def.HighLabel;

    private bool _showFlag;
    public bool ShowFlag { get => _showFlag; set => SetProperty(ref _showFlag, value); }

    public bool IsApplicable => Def.VisibleWhen?.Invoke(_target()) ?? true;

    public bool Matches(string query)
    {
        var haystack = Def.Label + " " + Def.Help + " " + Def.Flag + " " + Def.Keywords +
                       (Def.Options.Count > 0 ? " " + string.Join(' ', Def.Options.Select(o => o.Label)) : "");
        var tokens = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return tokens.Length > 0 && tokens.All(t => haystack.Contains(t, StringComparison.CurrentCultureIgnoreCase));
    }

    public bool DiffersFrom(EncodeSettings baseline) => !Equals(Def.Get(_target()), Def.Get(baseline));

    private void Write(object? value)
    {
        Def.Set(_target(), value);
        OnPropertyChanged(string.Empty);
        Changed?.Invoke();
    }

    public OptionItem? SelectedOption
    {
        get
        {
            var current = Def.Get(_target());
            return Def.Options.FirstOrDefault(o => Equals(o.Value, current));
        }
        set { if (value is not null) Write(value.Value); }
    }

    public bool BoolValue
    {
        get => Def.Get(_target()) is true;
        set => Write(value);
    }

    public string BoolText => BoolValue ? Def.OnText : Def.OffText;

    public double SliderValue
    {
        get => Def.Get(_target()) is double d ? d : Def.Min;
        set => Write(Math.Round(value));
    }

    public string SliderText => SliderValue.ToString("0", CultureInfo.InvariantCulture) + Def.Unit;

    public string NumberText
    {
        get => Def.Get(_target()) is double d ? Def.IsTime ? Format.Time(d) : d.ToString("0.###", CultureInfo.CurrentCulture) : "";
        set
        {
            var t = value?.Trim().Replace(',', '.') ?? "";
            if (t.Length == 0) Write(null);
            else if (Def.IsTime)
            {
                // Okunamayan yazı ayarı değiştirmez; kutu eski değere döner.
                if (Format.TryParseTime(t, out var seconds)) Write(seconds);
                else OnPropertyChanged();
            }
            else if (double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d >= 0) Write(d);
            else OnPropertyChanged();
        }
    }

    public string TextValue
    {
        get => Def.Get(_target()) as string ?? "";
        set => Write(value?.Trim() ?? "");
    }

    public bool HasText => TextValue.Length > 0;

    public void Refresh() => OnPropertyChanged(string.Empty);
}

public sealed partial class SettingSectionViewModel(SectionInfo info) : ObservableObject
{
    public SectionInfo Info { get; } = info;
    public string Title => Info.Title;
    public string Subtitle => Info.Subtitle;
    public string Anchor => Info.Key;
    public ObservableCollection<SettingItemViewModel> All { get; } = [];
    public ObservableCollection<SettingItemViewModel> Visible { get; } = [];

    [ObservableProperty] private bool _isVisible = true;
    [ObservableProperty] private bool _isActive;
    [ObservableProperty] private bool _hasChanges;
    public string CountText => Visible.Count.ToString(CultureInfo.InvariantCulture);
    public void NotifyCount() => OnPropertyChanged(nameof(CountText));
}

/// <summary>
/// "Tüm ayarlar" ekranı. Bir işin (ya da bir ön ayarın) EncodeSettings nesnesini şemadan üretilen
/// satırlarla düzenler. Basit modda Expert=true satırlar gizlenir; arama iki modu birden tarar.
/// Kuyruktaki bir dosya için açıldığında o dosyanın sayfasıdır: medya bilgisi ve günlük öteki sekmelerdedir.
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject, ISearchable
{
    private readonly AppServices _services;
    private readonly INavigator _nav;
    private readonly Func<EncodeSettings> _target;
    private readonly Action _onChanged;
    private readonly Action? _applyToAll;
    private readonly Action? _applyToSelected;
    private readonly Preset? _preset;
    private readonly JobViewModel? _job;
    private readonly Action? _openPreview;
    private readonly MediaInfo? _media;
    private readonly List<SettingItemViewModel> _items = [];
    private readonly EncodeSettings _initialSnapshot;
    private readonly string _initialJson;
    private readonly EncodeSettings _baseline;

    public SettingsViewModel(AppServices services, INavigator nav, string title, string subtitle,
                             Func<EncodeSettings> target, MediaInfo? media, Action onChanged,
                             Preset? preset = null, Action? applyToAll = null, Action? applyToSelected = null, int selectedCount = 0,
                             JobViewModel? job = null, Action? openPreview = null)
    {
        _services = services;
        _nav = nav;
        _target = target;
        _media = media;
        _onChanged = onChanged;
        _applyToAll = applyToAll;
        _applyToSelected = applyToSelected;
        ApplyToSelectedLabel = Loc.T("Seçili {0} dosyanın hepsine uygula", selectedCount);
        _preset = preset;
        _job = job;
        _openPreview = openPreview;
        Title = title;
        Subtitle = subtitle;
        Tabs = [new("settings", Loc.T("Ayarlar")), new("info", Loc.T("Dosya bilgisi")), new("log", Loc.T("Günlük"))];
        _selectedTab = Tabs[0];
        _expertMode = services.Settings.ExpertMode;
        _initialSnapshot = target().Clone();
        _initialJson = System.Text.Json.JsonSerializer.Serialize(_initialSnapshot, Json.Options);
        _baseline = job is not null ? job.Job.Preset.Settings : new EncodeSettings();

        var defs = SettingsSchema.Build();
        foreach (var info in SettingsSchema.Sections)
        {
            var section = new SettingSectionViewModel(info);
            foreach (var def in defs.Where(d => d.Section == info.Key))
            {
                var item = new SettingItemViewModel(def, target);
                item.Changed += OnItemChanged;
                section.All.Add(item);
                _items.Add(item);
            }
            Sections.Add(section);
        }
        TracksText = media is null ? "" : DescribeTracks(media);
        ApplyFilter();
        RefreshSummary();
    }

    private static string DescribeTracks(MediaInfo m)
    {
        var lines = new List<string>();
        if (m.IsMerged)
        {
            lines.Add(m.Merge == MergeMode.Demuxer
                ? Loc.T("Birleştirme: {0} dosya, aynı biçimde. Video ve ses “Kopyala” seçilirse yeniden kodlanmadan eklenir.", m.Parts.Count)
                : Loc.T("Birleştirme: {0} dosya, biçimleri farklı ({1}). İlk dosyanın boyutuna getirilip yeniden kodlanır.", m.Parts.Count, m.MergeDifference));
            const int shown = 6;
            lines.AddRange(m.Parts.Take(shown).Select((p, i) => $"  {i + 1}. {System.IO.Path.GetFileName(p.Path)} ({Format.Duration(p.Duration)})"));
            if (m.Parts.Count > shown) lines.Add(Loc.T("  … ve {0} dosya daha", m.Parts.Count - shown));
        }
        if (m.Audio.Count > 0)
            lines.Add(Loc.T("Ses: ") + string.Join(", ", m.Audio.Select(a =>
                $"{TrackSelector.DisplayName(a.Language)} ({CodecNames.Pretty(a.Codec)} {ChannelName(a.Channels)})")));
        if (m.Subtitles.Count > 0)
            lines.Add(Loc.T("Altyazı: ") + string.Join(", ", m.Subtitles.Select(x =>
                TrackSelector.DisplayName(x.Language) + (x.IsForced ? Loc.T(" (zorunlu)") : "") + (x.IsText ? "" : Loc.T(" (resim)")))));
        return string.Join("\n", lines);
    }

    private static string ChannelName(int channels) => channels switch
    {
        1 => "mono", 2 => "stereo", 6 => "5.1", 8 => "7.1", 0 => "", _ => channels.ToString(CultureInfo.InvariantCulture) + Loc.T(" kanal")
    };

    public string Title { get; }
    public string Subtitle { get; }
    /// <summary>Sayfası açılan dosya; ön ayar düzenlenirken null.</summary>
    public JobViewModel? Job => _job;
    public bool HasJob => _job is not null;
    public IReadOnlyList<PageTab> Tabs { get; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowSettings), nameof(ShowInfo), nameof(ShowLog))]
    private PageTab _selectedTab;
    public bool ShowSettings => SelectedTab.Key == "settings";
    public bool ShowInfo => SelectedTab.Key == "info";
    public bool ShowLog => SelectedTab.Key == "log";
    public void OpenTab(string key) => SelectedTab = Tabs.First(t => t.Key == key);

    public ObservableCollection<SettingSectionViewModel> Sections { get; } = [];
    public bool IsJobMode => _applyToAll is not null;
    public bool CanApplyToSelected => _applyToSelected is not null;
    public string ApplyToSelectedLabel { get; }
    public bool IsPresetMode => _preset is not null;
    public bool CanPreview => _openPreview is not null;

    [ObservableProperty] private bool _expertMode;
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private string _commandPreview = "";
    [ObservableProperty] private string _resultText = "";
    [ObservableProperty] private string _estimateText = "";
    [ObservableProperty] private string _sizeDeltaText = "";
    [ObservableProperty] private bool _hasSizeDelta;
    [ObservableProperty] private bool _isEstimateLarger;
    [ObservableProperty] private string _trimSummary = "";
    public bool HasTrimSummary => TrimSummary.Length > 0;
    [ObservableProperty] private string _sourceText = "";
    /// <summary>Kaynaktaki ses ve altyazı parçaları: "Dile göre" seçiminde neyin yazılacağını gösterir.</summary>
    public string TracksText { get; private set; } = "";
    public bool HasTracks => TracksText.Length > 0;
    [ObservableProperty] private bool _noResults;
    [ObservableProperty] private string _noResultsText = "";
    [ObservableProperty] private string _newPresetName = "";
    [ObservableProperty] private bool _hasChangesFromOpen;
    [ObservableProperty] private bool _canResetToPreset;
    public ObservableCollection<string> Warnings { get; } = [];

    public string SearchPlaceholder => Loc.T("Ayar ara: keyint, loudnorm, HDR…");
    public string ModeHint => ExpertMode
        ? Loc.T("Uzman modunda her ayar ve karşılık gelen FFmpeg bayrağı görünür.")
        : Loc.T("Basit modda en çok kullanılan ayarlar var. Uzman’a geçince gelişmiş ayarlar da açılır; arama ikisini birden tarar.");

    /// <summary>Basit / Uzman seçicisi. Aynı değere bağlı iki radyo düğmesi birbirinin seçimini geri yazıp ikisi de boş kalabiliyordu.</summary>
    public int ModeIndex
    {
        get => ExpertMode ? 1 : 0;
        set { if (value >= 0) ExpertMode = value == 1; }
    }

    partial void OnExpertModeChanged(bool value)
    {
        _services.Settings.ExpertMode = value;
        OnPropertyChanged(nameof(ModeHint));
        OnPropertyChanged(nameof(ModeIndex));
        ApplyFilter();
    }

    partial void OnSearchTextChanged(string value)
    {
        if (value.Length > 0) SelectedTab = Tabs[0];   // arama kutusu ayar arar: sonuçlar görünsün
        ApplyFilter();
        _nav.SyncSearch();
    }

    partial void OnTrimSummaryChanged(string value) => OnPropertyChanged(nameof(HasTrimSummary));

    [RelayCommand] private void ClearSearch() => SearchText = "";

    public void SetActiveSection(SettingSectionViewModel? active)
    {
        foreach (var s in Sections) s.IsActive = ReferenceEquals(s, active);
    }

    private void OnItemChanged()
    {
        _onChanged();
        // Bir ayar diğerlerinin görünürlüğünü değiştirebilir (ör. codec → ProRes profili)
        foreach (var i in _items) i.Refresh();
        ApplyFilter();
        RefreshSummary();
    }

    private void ApplyFilter()
    {
        var q = SearchText.Trim();
        var total = 0;
        var hiddenMatches = new List<string>();
        foreach (var section in Sections)
        {
            var desired = new List<SettingItemViewModel>();
            var sectionChanged = false;
            foreach (var item in section.All)
            {
                item.ShowFlag = ExpertMode || q.Length > 0;
                var applicable = item.IsApplicable;
                if (applicable && item.DiffersFrom(_baseline)) sectionChanged = true;
                var show = q.Length > 0 ? item.Matches(q) && applicable : applicable && (ExpertMode || !item.IsExpert);
                if (show) desired.Add(item);
                else if (q.Length > 0 && !applicable && item.Matches(q)) hiddenMatches.Add(item.Label);
            }
            // Yalnızca üyelik değiştiyse yeniden kur: aksi halde sürüklenen kaydırıcı ya da odaktaki kutu yeniden yaratılır
            if (!desired.SequenceEqual(section.Visible))
            {
                section.Visible.Clear();
                foreach (var d in desired) section.Visible.Add(d);
            }
            section.IsVisible = section.Visible.Count > 0;
            section.HasChanges = sectionChanged;
            section.NotifyCount();
            total += section.Visible.Count;
        }
        if (!Sections.Any(s => s.IsVisible && s.IsActive))
            SetActiveSection(Sections.FirstOrDefault(s => s.IsVisible));

        NoResults = q.Length > 0 && total == 0;
        NoResultsText = hiddenMatches.Count > 0
            ? Loc.T("“{0}” şu anki dosya türü ya da ayarlarla gizli ({1}).", q, string.Join(", ", hiddenMatches.Take(3)))
            : Loc.T("“{0}” ile eşleşen ayar yok. FFmpeg bayrak adıyla da arayabilirsiniz (ör. -g, -bf).", q);
    }

    private void RefreshSummary()
    {
        var current = _target();
        var currentJson = System.Text.Json.JsonSerializer.Serialize(current, Json.Options);
        HasChangesFromOpen = currentJson != _initialJson;
        CanResetToPreset = _job is not null && currentJson != System.Text.Json.JsonSerializer.Serialize(_job.Job.Preset.Settings, Json.Options);

        var r = SettingsNormalizer.Normalize(current, _media);
        Warnings.Clear();
        foreach (var w in r.Warnings) Warnings.Add(w);

        var s = r.Settings;
        if (s.Video.RateControl == RateControl.TargetQuality)
        {
            // Ölçüm yapılabiliyor mu sorusunun cevabı ayarlarda değil, kurulu ffmpeg'dedir; normalleştirici bunu bilemez.
            Warnings.Add(_services.Encoders.CanMeasureVmaf || !_services.EncodersDetected
                ? Loc.T("Kalite değeri kodlamadan önce ölçülerek bulunur; komuttaki değer ({0}) ve tahmini boyut yalnızca başlangıçtır.", s.Video.Quality)
                : Loc.T("Bu FFmpeg'de VMAF ölçümü (libvmaf) yok: hedef kalite aranamaz ve “Kalite seviyesi”ndeki değer ({0}) kullanılır. Uygulama ayarlarındaki “FFmpeg'i indir” düğmesinin kurduğu derlemede ölçüm vardır.", s.Video.Quality));
        }
        var codec = s.Video.Codec == VideoCodec.None || EncodeSettings.IsAudioOnly(s.Container)
            ? Loc.T("{0} ses", s.Audio.Codec)
            : s.Container == Container.Gif ? Loc.T("256 renk")
            : $"{CodecNames.Pretty(s.Video.Codec)}{(s.Video.TenBit ? " 10-bit" : "")}";
        ResultText = $"{codec} · {s.Container.ToString().ToUpperInvariant()}";
        SourceText = _media is null ? "—" : $"{_media.ShortDescription} · {Format.Bytes(_media.SizeBytes)}";

        if (_media is not null)
        {
            var est = TargetSizeCalculator.EstimateBytes(s, _media);
            EstimateText = "≈ " + Format.Bytes(est);
            HasSizeDelta = _media.SizeBytes > 0 && est > 0;
            IsEstimateLarger = _media.SizeBytes > 0 && est > _media.SizeBytes;
            if (HasSizeDelta)
            {
                var change = (est / (double)_media.SizeBytes - 1) * 100;
                SizeDeltaText = $"{(change <= 0 ? "−" : "+")}{Math.Abs(change):0}%";
            }
            else SizeDeltaText = "";

            if (s.TrimStart is > 0 || s.TrimEnd is > 0)
            {
                var startSec = s.TrimStart ?? 0;
                var endSec = s.TrimEnd is > 0 ? Math.Min(s.TrimEnd.Value, _media.Duration.TotalSeconds) : _media.Duration.TotalSeconds;
                var span = Math.Max(0, endSec - startSec);
                TrimSummary = Loc.T("Kesim: {0} – {1} ({2})", Format.Time(startSec), Format.Time(endSec), Format.Duration(TimeSpan.FromSeconds(span)));
            }
            else TrimSummary = "";

            var enc = s.Video.Codec == VideoCodec.None ? null : _services.Encoders.Resolve(s.Video.Codec, s.Video.Backend);
            var args = ArgumentBuilder.Build(new BuildRequest
            {
                Media = _media,
                Settings = s,
                Encoder = _media.HasVideo ? enc : null,
                OutputPath = Loc.T("çıktı") + EncodeSettings.ExtensionFor(s.Container),
                Pass = s.Video.TwoPass && s.Video.UsesBitrate && enc?.Name is "libx264" or "libx265" or "libvpx-vp9" ? 2 : 0,
                PassLogFile = "pass"
            });
            CommandPreview = ArgSplitter.ToCommandLine("ffmpeg", args);
        }
        else
        {
            EstimateText = "—";
            HasSizeDelta = false;
            IsEstimateLarger = false;
            SizeDeltaText = "";
            TrimSummary = "";
            CommandPreview = Loc.T("Komut önizlemesi için kuyruğa bir dosya ekleyin.");
        }
    }

    private void ReplaceTarget(EncodeSettings source)
    {
        var copy = source.Clone();
        var dst = _target();
        dst.Container = copy.Container;
        dst.Video = copy.Video;
        dst.Picture = copy.Picture;
        dst.Color = copy.Color;
        dst.Audio = copy.Audio;
        dst.Subtitles = copy.Subtitles;
        dst.Metadata = copy.Metadata;
        dst.Custom = copy.Custom;
        dst.TrimStart = copy.TrimStart;
        dst.TrimEnd = copy.TrimEnd;
        dst.Speed = copy.Speed;
        dst.FadeIn = copy.FadeIn;
        dst.FadeOut = copy.FadeOut;
    }

    [RelayCommand]
    private void RevertChanges()
    {
        if (!HasChangesFromOpen) return;
        ReplaceTarget(_initialSnapshot);
        if (_job is not null) _job.Refresh();
        else _onChanged();
        foreach (var i in _items) i.Refresh();
        ApplyFilter();
        RefreshSummary();
        _nav.ShowBanner(Loc.T("Bu ekrandaki değişiklikler geri alındı."), BannerKind.Info);
    }

    [RelayCommand]
    private void ResetToPreset()
    {
        if (_job is null) return;
        ReplaceTarget(_job.Job.Preset.Settings);
        _job.Job.IsCustomized = false;
        _job.Refresh();
        foreach (var i in _items) i.Refresh();
        ApplyFilter();
        RefreshSummary();
        _nav.ShowBanner(Loc.T("“{0}” ön ayarına sıfırlandı.", _job.Job.Preset.Name), BannerKind.Info);
    }

    [RelayCommand] private void OpenPreview() => _openPreview?.Invoke();
    [RelayCommand] private void Back() => _nav.GoBack();

    [RelayCommand] private void CopyCommand() => _nav.Copy(CommandPreview, Loc.T("Komut panoya kopyalandı."));

    [RelayCommand]
    private void CopyDetails()
    {
        if (_job is { HasDetails: true }) _nav.Copy(_job.DetailsText, Loc.T("Dosya bilgisi panoya kopyalandı."));
    }

    [RelayCommand]
    private void CopyLog()
    {
        if (_job is { HasLog: true }) _nav.Copy(_job.LogText, Loc.T("Günlük panoya kopyalandı."));
    }

    [RelayCommand]
    private void SaveAsPreset()
    {
        var name = string.IsNullOrWhiteSpace(NewPresetName) ? Loc.T("Yeni ön ayar ") + DateTime.Now.ToString("HH.mm", CultureInfo.InvariantCulture) : NewPresetName.Trim();
        var p = new Preset
        {
            Name = name,
            Tag = Core.Output.OutputPathResolver.SanitizeFileName(Core.Output.OutputPathResolver.Transliterate(name).ToLowerInvariant().Replace(' ', '-')),
            Settings = _target().Clone(),
            Description = Loc.T("Tüm ayarlar ekranından kaydedildi.")
        };
        _services.Presets.Add(p);
        NewPresetName = "";
        _nav.ShowBanner(Loc.T("“{0}” ön ayarı kaydedildi.", name), BannerKind.Success);
    }

    [RelayCommand] private void ApplyToAll() => _applyToAll?.Invoke();
    [RelayCommand] private void ApplyToSelected() => _applyToSelected?.Invoke();
}
