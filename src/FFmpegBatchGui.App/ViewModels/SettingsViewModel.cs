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
    private readonly Func<IEnumerable<EncodeSettings>>? _writeTo;
    public SettingDefinition Def { get; }
    public event Action? Changed;

    public SettingItemViewModel(SettingDefinition def, Func<EncodeSettings> target, Func<IEnumerable<EncodeSettings>>? writeTo = null)
    {
        Def = def;
        _target = target;
        _writeTo = writeTo;
        BrowseCommand = new AsyncRelayCommand(Browse);
        ClearCommand = new RelayCommand(() => Write(""));
    }

    /// <summary>Dosya türündeki ayarlar için: "Gözat" ve "Kaldır".</summary>
    public IRelayCommand BrowseCommand { get; }
    public IRelayCommand ClearCommand { get; }

    private async Task Browse()
    {
        string? start = null;
        var current = TextValue;
        try
        {
            if (current.Length > 0 && System.IO.Path.GetDirectoryName(current) is { Length: > 0 } dir && System.IO.Directory.Exists(dir))
                start = dir;
        }
        catch (ArgumentException) { /* elle yazılmış bozuk yol */ }
        var files = await Ui.OpenFilesAsync(Def.Label, Def.FileFilter, multiple: false, startFolder: start);
        if (files.Count > 0) Write(files[0]);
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

    public bool Matches(string query) =>
        (Def.Label + " " + Def.Help + " " + Def.Flag + " " + Def.Keywords).Contains(query, StringComparison.CurrentCultureIgnoreCase);

    private void Write(object? value)
    {
        // Ana ekrandaki panelde tek değişiklik bütün hedef dosyalara yazılır; gösterilen değer yine _target()'tan okunur.
        foreach (var s in _writeTo?.Invoke() ?? [_target()]) Def.Set(s, value);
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

    public string SliderText => SliderValue.ToString("0", CultureInfo.InvariantCulture);

    public string NumberText
    {
        get => Def.Get(_target()) is double d ? d.ToString("0.###", CultureInfo.CurrentCulture) : "";
        set
        {
            var t = value?.Trim().Replace(',', '.') ?? "";
            if (t.Length == 0) Write(null);
            else if (double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d >= 0) Write(d);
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

public sealed class SettingSectionViewModel(SectionInfo info) : ObservableObject
{
    public SectionInfo Info { get; } = info;
    public string Title => Info.Title;
    public string Subtitle => Info.Subtitle;
    public string Anchor => Info.Key;
    /// <summary>Çip listesinde ekran okuyucunun okuyacağı ad.</summary>
    public override string ToString() => Title;
    public ObservableCollection<SettingItemViewModel> All { get; } = [];
    public ObservableCollection<SettingItemViewModel> Visible { get; } = [];

    private bool _isVisible = true;
    public bool IsVisible { get => _isVisible; set => SetProperty(ref _isVisible, value); }
    public string CountText => Visible.Count.ToString(CultureInfo.InvariantCulture);
    public void NotifyCount() => OnPropertyChanged(nameof(CountText));
}

/// <summary>
/// "Tüm ayarlar" ekranı. Bir işin (ya da bir ön ayarın) EncodeSettings nesnesini şemadan üretilen
/// satırlarla düzenler. Basit modda Expert=true satırlar gizlenir; arama iki modu birden tarar.
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject, ISearchable
{
    private readonly AppServices _services;
    private readonly INavigator _nav;
    private readonly Func<EncodeSettings> _target;
    private readonly Action _onChanged;
    private readonly IReadOnlyList<JobViewModel> _jobs;
    private readonly Preset? _preset;
    private readonly Func<MediaInfo?> _media;
    private readonly List<SettingItemViewModel> _items = [];

    public SettingsViewModel(AppServices services, INavigator nav, string title, string subtitle,
                             Func<EncodeSettings> target, MediaInfo? media, Action onChanged,
                             IReadOnlyList<JobViewModel>? jobs = null, Preset? preset = null,
                             Func<IEnumerable<EncodeSettings>>? writeTo = null, Func<MediaInfo?>? liveMedia = null)
    {
        _services = services;
        _nav = nav;
        _target = target;
        _media = liveMedia ?? (() => media);
        _onChanged = onChanged;
        _jobs = jobs ?? [];
        _preset = preset;
        Title = title;
        Subtitle = subtitle;
        _expertMode = services.Settings.ExpertMode;

        var defs = SettingsSchema.Build();
        foreach (var info in SettingsSchema.Sections)
        {
            var section = new SettingSectionViewModel(info);
            foreach (var def in defs.Where(d => d.Section == info.Key))
            {
                var item = new SettingItemViewModel(def, target, writeTo);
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
    public ObservableCollection<SettingSectionViewModel> Sections { get; } = [];
    public bool IsJobMode => _jobs.Count > 0;
    public bool IsPresetMode => _preset is not null;

    [ObservableProperty] private bool _expertMode;
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private string _commandPreview = "";
    [ObservableProperty] private string _resultText = "";
    [ObservableProperty] private string _estimateText = "";
    [ObservableProperty] private string _sourceText = "";
    /// <summary>Kaynaktaki ses ve altyazı parçaları: "Dile göre" seçiminde neyin yazılacağını gösterir.</summary>
    public string TracksText { get; private set; } = "";
    public bool HasTracks => TracksText.Length > 0;
    [ObservableProperty] private bool _noResults;
    /// <summary>Ana ekrandaki panel bölümleri sekme gibi gösterir: bir seferde yalnızca seçili bölümün satırları görünür.</summary>
    [ObservableProperty] private SettingSectionViewModel? _selectedSection;
    [ObservableProperty] private string _newPresetName = "";
    public ObservableCollection<string> Warnings { get; } = [];

    public string SearchPlaceholder => Loc.T("Ayar ara: keyint, loudnorm, HDR…");
    public string ModeHint => ExpertMode
        ? Loc.T("Uzman modunda her ayar ve karşılık gelen FFmpeg bayrağı görünür.")
        : Loc.T("Basit modda en çok kullanılan ayarlar var. Uzman’a geçince gelişmiş ayarlar da açılır; arama ikisini birden tarar.");

    partial void OnExpertModeChanged(bool value)
    {
        _services.Settings.ExpertMode = value;
        OnPropertyChanged(nameof(ModeHint));
        ApplyFilter();
    }

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    public string NoResultsText => Loc.T("“{0}” ile eşleşen ayar yok. FFmpeg bayrak adıyla da arayabilirsiniz (ör. -g, -bf).", SearchText.Trim());

    [RelayCommand] private void SetBasic() => ExpertMode = false;
    [RelayCommand] private void SetExpert() => ExpertMode = true;

    private void OnItemChanged()
    {
        _onChanged();
        Refresh();
    }

    /// <summary>
    /// Satırları ve özeti hedeften yeniden okur. Bir ayar diğerlerinin görünürlüğünü değiştirebilir
    /// (ör. codec → ProRes profili); ana ekrandaki panelde ayrıca hedefin kendisi değişir (başka dosya seçilir).
    /// </summary>
    public void Refresh()
    {
        foreach (var i in _items) i.Refresh();
        ApplyFilter();
        RefreshSummary();
    }

    private void ApplyFilter()
    {
        var q = SearchText.Trim();
        var total = 0;
        foreach (var section in Sections)
        {
            var desired = new List<SettingItemViewModel>();
            foreach (var item in section.All)
            {
                item.ShowFlag = ExpertMode || q.Length > 0;
                var show = q.Length > 0 ? item.Matches(q) && item.IsApplicable : item.IsApplicable && (ExpertMode || !item.IsExpert);
                if (show) desired.Add(item);
            }
            // Yalnızca üyelik değiştiyse yeniden kur: aksi halde sürüklenen kaydırıcı ya da odaktaki kutu yeniden yaratılır
            if (!desired.SequenceEqual(section.Visible))
            {
                section.Visible.Clear();
                foreach (var d in desired) section.Visible.Add(d);
            }
            section.IsVisible = section.Visible.Count > 0;
            section.NotifyCount();
            total += section.Visible.Count;
        }
        NoResults = q.Length > 0 && total == 0;
        OnPropertyChanged(nameof(NoResultsText));
        if (SelectedSection is not { IsVisible: true }) SelectedSection = Sections.FirstOrDefault(s => s.IsVisible);
    }

    private void RefreshSummary()
    {
        var media = _media();
        var r = SettingsNormalizer.Normalize(_target(), media);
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
            : $"{s.Video.Codec}{(s.Video.TenBit ? " 10-bit" : "")}";
        ResultText = $"{codec} · {s.Container.ToString().ToUpperInvariant()}";
        SourceText = media is null ? "—" : $"{media.ShortDescription} · {Format.Bytes(media.SizeBytes)}";
        EstimateText = media is null ? "—" : "≈ " + Format.Bytes(TargetSizeCalculator.EstimateBytes(s, media));

        if (media is not null)
        {
            var enc = s.Video.Codec == VideoCodec.None ? null : _services.Encoders.Resolve(s.Video.Codec, s.Video.Backend);
            var args = ArgumentBuilder.Build(new BuildRequest
            {
                Media = media,
                Settings = s,
                Encoder = media.HasVideo ? enc : null,
                OutputPath = Loc.T("çıktı") + EncodeSettings.ExtensionFor(s.Container),
                Pass = s.Video.TwoPass && s.Video.UsesBitrate && enc?.Name is "libx264" or "libx265" or "libvpx-vp9" ? 2 : 0,
                PassLogFile = "pass"
            });
            CommandPreview = ArgSplitter.ToCommandLine("ffmpeg", args);
        }
        else CommandPreview = Loc.T("Komut önizlemesi için kuyruğa bir dosya ekleyin.");
    }

    [RelayCommand] private void Back() => _nav.GoBack();

    [RelayCommand]
    private async Task CopyCommand()
    {
        if (await Ui.CopyAsync(CommandPreview)) _nav.ShowBanner(Loc.T("Komut panoya kopyalandı."), BannerKind.Success);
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

    [RelayCommand]
    private void ApplyToAll()
    {
        var count = 0;
        foreach (var j in _jobs.Where(j => !j.Job.IsFinished && j.Job.Status is not JobStatus.Running and not JobStatus.Paused))
        {
            if (ReferenceEquals(j.Job.Settings, _target())) continue;
            j.Job.Settings = _target().Clone();
            j.Job.IsCustomized = true;
            j.Refresh();
            count++;
        }
        _nav.ShowBanner(count == 0 ? Loc.T("Uygulanacak başka dosya yok.") : Loc.T("Ayarlar {0} dosyaya daha uygulandı.", count), BannerKind.Success);
    }
}
