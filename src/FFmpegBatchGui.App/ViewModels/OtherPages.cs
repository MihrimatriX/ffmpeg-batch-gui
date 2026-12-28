using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FFmpegBatchGui.App.Infrastructure;
using FFmpegBatchGui.App.Services;
using FFmpegBatchGui.Core.Models;
using FFmpegBatchGui.Core.Processes;
using FFmpegBatchGui.Core.Queue;
using Microsoft.Win32;

namespace FFmpegBatchGui.App.ViewModels;

/// <summary>Ön ayar özet kartındaki etiket–değer satırı.</summary>
public sealed record SpecRow(string Label, string Value);

/// <summary>Ön ayar kütüphanesi: listele, ara, oluştur, çoğalt, düzenle, kuyruğa uygula, sil, içe/dışa aktar.</summary>
public sealed partial class PresetsViewModel : ObservableObject, ISearchable
{
    private readonly AppServices _services;
    private readonly INavigator _nav;
    private readonly Action _presetsChanged;
    private readonly Func<Preset, int> _applyToQueue;
    private readonly Func<int> _pendingQueueCount;

    public PresetsViewModel(AppServices services, INavigator nav, Action presetsChanged,
        Func<Preset, int>? applyToQueue = null, Func<int>? pendingQueueCount = null)
    {
        _services = services;
        _nav = nav;
        _presetsChanged = presetsChanged;
        _applyToQueue = applyToQueue ?? (_ => 0);
        _pendingQueueCount = pendingQueueCount ?? (() => 0);
        PresetsView = Grouping.ByGroup(Presets);
        PresetsView.Filter = o => o is Preset p && Matches(p);
        Reload();
    }

    public ObservableCollection<Preset> Presets { get; } = [];
    /// <summary>Ön ayarlar, gruplarına ayrılmış ve süzülmüş halde (listenin kaynağı).</summary>
    public System.ComponentModel.ICollectionView PresetsView { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection), nameof(IsEditable), nameof(IsDefault), nameof(CanMakeDefault), nameof(CanApplyToQueue), nameof(SummaryText), nameof(SpecRows))]
    private Preset? _selected;

    [ObservableProperty] private string _searchText = "";

    public string SearchPlaceholder => Loc.T("Ön ayar ara");
    public bool HasSelection => Selected is not null;
    public bool IsEditable => Selected is { BuiltIn: false };
    public string DefaultPresetId => _services.Settings.DefaultPresetId;
    public bool IsDefault => Selected?.Id == _services.Settings.DefaultPresetId;
    public bool CanMakeDefault => Selected is not null && !IsDefault;
    public int PendingQueueCount => _pendingQueueCount();
    public bool CanApplyToQueue => Selected is not null && PendingQueueCount > 0;
    public string ApplyToQueueLabel => PendingQueueCount > 0
        ? Loc.T("Kuyruğa uygula ({0})", PendingQueueCount)
        : Loc.T("Kuyruğa uygula");
    public bool HasNoMatches => Presets.Count > 0 && PresetsView.IsEmpty;
    public string NoMatchesText => Loc.T("“{0}” ile eşleşen ön ayar bulunamadı.", SearchText.Trim());

    public string SummaryText => Selected?.Settings is { } s ? Summarize(s) : "";
    public IReadOnlyList<SpecRow> SpecRows => Selected?.Settings is { } s ? BuildSpecRows(s) : [];

    partial void OnSearchTextChanged(string value)
    {
        PresetsView.Refresh();
        if (Selected is null || !Matches(Selected))
            Selected = PresetsView.Cast<Preset>().FirstOrDefault();
        OnPropertyChanged(nameof(HasNoMatches));
        OnPropertyChanged(nameof(NoMatchesText));
        _nav.SyncSearch();
    }

    [RelayCommand] private void ClearSearch() => SearchText = "";

    /// <summary>Sayfaya dönüldüğünde kuyruk bekleyen sayısını ve seçili ön ayar özetini tazeler.</summary>
    public void RefreshOnEnter()
    {
        OnPropertyChanged(nameof(DefaultPresetId));
        OnPropertyChanged(nameof(IsDefault));
        OnPropertyChanged(nameof(CanMakeDefault));
        OnPropertyChanged(nameof(PendingQueueCount));
        OnPropertyChanged(nameof(CanApplyToQueue));
        OnPropertyChanged(nameof(ApplyToQueueLabel));
        OnPropertyChanged(nameof(SummaryText));
        OnPropertyChanged(nameof(SpecRows));
    }

    private bool Matches(Preset p)
    {
        if (string.IsNullOrWhiteSpace(SearchText)) return true;
        var summary = Summarize(p.Settings);
        foreach (var word in SearchText.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var hit = p.Name.Contains(word, StringComparison.CurrentCultureIgnoreCase)
                || p.Group.Contains(word, StringComparison.CurrentCultureIgnoreCase)
                || p.Description.Contains(word, StringComparison.CurrentCultureIgnoreCase)
                || p.Tag.Contains(word, StringComparison.CurrentCultureIgnoreCase)
                || summary.Contains(word, StringComparison.CurrentCultureIgnoreCase);
            if (!hit) return false;
        }
        return true;
    }

    private static string Summarize(EncodeSettings s)
    {
        if (s.Container == Container.Gif)
            return Loc.T("GIF · 256 renk") + Size(s) + (s.Picture.MaxFps is double gifFps ? $", {gifFps:0} fps" : "") + Loc.T(" · ses yok");
        var video = s.Video.Codec switch
        {
            VideoCodec.None => Loc.T("Video yok"),
            VideoCodec.Copy => Loc.T("Video kopyalanır"),
            // Kalite ayarı yalnızca kayıplı codec'lerde anlamlıdır; ProRes/DNxHR'de bit hızını profil belirler.
            VideoCodec.H264 or VideoCodec.Hevc or VideoCodec.Av1 or VideoCodec.Vp9 => CodecNames.Pretty(s.Video.Codec) + (s.Video.RateControl switch
            {
                RateControl.ConstantQuality => Loc.T(", kalite {0}", s.Video.Quality),
                RateControl.AverageBitrate => $", {s.Video.BitrateKbps} kbps",
                RateControl.TargetQuality => Loc.T(", hedef VMAF {0:0}", s.Video.TargetVmaf),
                _ => Loc.T(", en fazla {0} MB", s.Video.TargetSizeMb)
            }) + Size(s),
            VideoCodec.ProRes => $"ProRes {s.Video.ProResProfile}" + Size(s),
            VideoCodec.DnxHr => $"DNxHR {s.Video.DnxHrProfile.ToString().ToUpperInvariant()}" + Size(s),
            _ => CodecNames.Pretty(s.Video.Codec) + Size(s)
        };
        var audio = s.Audio.Codec switch
        {
            AudioCodec.None => Loc.T("ses yok"),
            AudioCodec.Copy => Loc.T("ses kopyalanır"),
            AudioCodec.Flac or AudioCodec.Alac or AudioCodec.Pcm => Loc.T("{0} kayıpsız", s.Audio.Codec.ToString().ToUpperInvariant()),
            _ => $"{s.Audio.Codec} {s.Audio.BitrateKbps} kbps" + (s.Audio.Normalize ? $", {s.Audio.TargetLufs} LUFS" : "")
        };
        return $"{s.Container.ToString().ToUpperInvariant()} · {video} · {audio}";

        static string Size(EncodeSettings e) =>
            (e.Picture.CropAspect is { } aspect ? Loc.T(", {0} kırpma", aspect) : "") + (e.Picture.MaxHeight is int h ? Loc.T(", en fazla {0}p", h) : "");
    }

    private static IReadOnlyList<SpecRow> BuildSpecRows(EncodeSettings s)
    {
        var rows = new List<SpecRow>();
        var container = s.Container.ToString().ToUpperInvariant();
        if (s.Container is Container.Mp4 or Container.Mov && s.Metadata.FastStart)
            container += " · " + Loc.T("Hızlı başlangıç");
        rows.Add(new(Loc.T("Kapsayıcı"), container));

        if (s.Container == Container.Gif)
        {
            var gifQuality = s.Video.GifQuality switch
            {
                GifQuality.Best => Loc.T("En iyi"),
                GifQuality.Small => Loc.T("Küçük"),
                _ => Loc.T("Dengeli")
            };
            rows.Add(new(Loc.T("Video"), Loc.T("GIF · 256 renk ({0})", gifQuality)));
        }
        else if (!EncodeSettings.IsAudioOnly(s.Container))
        {
            var video = s.Video.Codec switch
            {
                VideoCodec.None => Loc.T("Video yok"),
                VideoCodec.Copy => Loc.T("Kaynak video kopyalanır"),
                VideoCodec.H264 or VideoCodec.Hevc or VideoCodec.Av1 or VideoCodec.Vp9 => $"{CodecNames.Pretty(s.Video.Codec)} · " + (s.Video.RateControl switch
                {
                    RateControl.ConstantQuality => Loc.T("kalite {0}", s.Video.Quality),
                    RateControl.AverageBitrate => $"{s.Video.BitrateKbps} kbps",
                    RateControl.TargetQuality => Loc.T("hedef VMAF {0:0}", s.Video.TargetVmaf),
                    _ => Loc.T("en fazla {0} MB", s.Video.TargetSizeMb)
                }) + (s.Video.TenBit ? " · 10-bit" : ""),
                VideoCodec.ProRes => $"ProRes {s.Video.ProResProfile}",
                VideoCodec.DnxHr => $"DNxHR {s.Video.DnxHrProfile.ToString().ToUpperInvariant()}",
                _ => s.Video.Codec.ToString()
            };
            rows.Add(new(Loc.T("Video"), video));
        }

        if (!EncodeSettings.IsAudioOnly(s.Container) && s.Video.Codec != VideoCodec.None)
        {
            var pic = new List<string>();
            if (s.Picture.MaxHeight is int h) pic.Add(Loc.T("En fazla {0}p", h));
            if (s.Picture.MaxFps is double fps) pic.Add($"{fps:0.##} fps");
            if (s.Picture.CropAspect is { } aspect) pic.Add(Loc.T("{0} kırpma", aspect));
            if (s.Picture.AutoCrop) pic.Add(Loc.T("Otomatik kırpma"));
            if (s.Picture.Rotate != 0) pic.Add(Loc.T("{0}° döndür", s.Picture.Rotate));
            if (s.Picture.FlipHorizontal || s.Picture.FlipVertical) pic.Add(Loc.T("Yansıt"));
            if (s.Color.ToneMapToSdr) pic.Add("HDR → SDR");
            if (s.Picture.Watermark.IsEnabled) pic.Add(Loc.T("Filigran"));
            if (s.ChangesSpeed) pic.Add($"{s.Speed:0.##}×");
            rows.Add(new(Loc.T("Görüntü"), pic.Count == 0 ? Loc.T("Kaynakla aynı") : string.Join(" · ", pic)));
        }

        var audio = s.Container == Container.Gif || s.Audio.Codec == AudioCodec.None
            ? Loc.T("Ses yok")
            : s.Audio.Codec switch
            {
                AudioCodec.Copy => Loc.T("Kaynak ses kopyalanır"),
                AudioCodec.Flac or AudioCodec.Alac or AudioCodec.Pcm => Loc.T("{0} kayıpsız", s.Audio.Codec.ToString().ToUpperInvariant()),
                _ => $"{s.Audio.Codec.ToString().ToUpperInvariant()} {s.Audio.BitrateKbps} kbps"
                     + (s.Audio.Normalize ? $" · {s.Audio.TargetLufs:0.#} LUFS"
                         : Math.Abs(s.Audio.GainDb) > 0.05 ? $" · {s.Audio.GainDb:+0.#;−0.#} dB" : "")
            };
        rows.Add(new(Loc.T("Ses"), audio));

        if (!EncodeSettings.IsAudioOnly(s.Container) && s.Container != Container.Gif)
        {
            var subs = s.Subtitles.Mode switch
            {
                SubtitleMode.Drop => Loc.T("Kaldır"),
                SubtitleMode.BurnIn => Loc.T("Görüntüye göm"),
                _ => s.Subtitles.IncludeSidecar ? Loc.T("Koru (yan dosya dahil)") : Loc.T("Koru")
            };
            rows.Add(new(Loc.T("Altyazı"), subs));
        }

        var custom = string.Join("  ", new[] { s.Custom.InputArgs, s.Custom.ExtraVideoFilter, s.Custom.OutputArgs }
            .Where(x => !string.IsNullOrWhiteSpace(x)));
        if (custom.Length > 0) rows.Add(new(Loc.T("Özel bayraklar"), custom));

        return rows;
    }

    private void Reload(string? selectId = null)
    {
        var keep = selectId ?? Selected?.Id;
        Grouping.Sync(Presets, _services.Presets.All, PresetsView);
        if (selectId is not null && !string.IsNullOrWhiteSpace(SearchText) && !PresetsView.Cast<Preset>().Any(p => p.Id == selectId))
            SearchText = "";
        Selected = PresetsView.Cast<Preset>().FirstOrDefault(p => p.Id == keep)
            ?? PresetsView.Cast<Preset>().FirstOrDefault();
        OnPropertyChanged(nameof(DefaultPresetId));
        OnPropertyChanged(nameof(HasNoMatches));
        OnPropertyChanged(nameof(NoMatchesText));
        OnPropertyChanged(nameof(SummaryText));
        OnPropertyChanged(nameof(SpecRows));
        _presetsChanged();
    }

    [RelayCommand]
    private void CreateNew()
    {
        var basePreset = _services.Presets.Default(_services.Settings.DefaultPresetId);
        var created = basePreset.Clone(Loc.T("Yeni ön ayar"));
        created.Group = Loc.T("Özel");
        created.Description = "";
        created.Tag = Loc.T("ozel");
        _services.Presets.Add(created);
        Reload(created.Id);
        OpenEditor(created);
    }

    [RelayCommand]
    private void Duplicate()
    {
        if (Selected is null) return;
        var copy = _services.Presets.Add(Selected.Clone(Selected.Name + Loc.T(" (kopya)")));
        Reload(copy.Id);
    }

    [RelayCommand]
    private void Delete()
    {
        if (Selected is not { BuiltIn: false } p) return;
        var wasDefault = _services.Settings.DefaultPresetId == p.Id;
        _services.Presets.Remove(p);
        if (wasDefault)
        {
            _services.Settings.DefaultPresetId = _services.Presets.Default(null).Id;
            _services.SaveSettings();
        }
        Reload();
        _nav.ShowBanner(Loc.T("“{0}” ön ayarı silindi.", p.Name), BannerKind.Info, Loc.T("Geri al"), () =>
        {
            _services.Presets.Add(p);
            if (wasDefault)
            {
                _services.Settings.DefaultPresetId = p.Id;
                _services.SaveSettings();
            }
            Reload(p.Id);
        });
    }

    [RelayCommand]
    private void MakeDefault()
    {
        if (Selected is null || IsDefault) return;
        _services.Settings.DefaultPresetId = Selected.Id;
        _services.SaveSettings();
        OnPropertyChanged(nameof(DefaultPresetId));
        OnPropertyChanged(nameof(IsDefault));
        OnPropertyChanged(nameof(CanMakeDefault));
        _nav.ShowBanner(Loc.T("Yeni eklenen dosyalar artık “{0}” ile gelecek.", Selected.Name), BannerKind.Success);
    }

    [RelayCommand]
    private void ApplyToQueue()
    {
        if (Selected is not { } p) return;
        var count = _applyToQueue(p);
        RefreshOnEnter();
        if (count == 0)
        {
            _nav.ShowBanner(Loc.T("Kuyrukta bekleyen dosya yok."), BannerKind.Info);
            return;
        }
        _nav.ShowBanner(Loc.T("“{0}” kuyruktaki {1} bekleyen dosyaya uygulandı.", p.Name, count),
            BannerKind.Success, Loc.T("Kuyruğa git"), () => _nav.NavigateByKey("queue"));
    }

    [RelayCommand]
    private void Edit()
    {
        if (Selected is null) return;
        var target = Selected;
        if (target.BuiltIn)
        {
            target = _services.Presets.Add(target.Clone(target.Name + Loc.T(" (benim)")));
            Reload(target.Id);
            _nav.ShowBanner(Loc.T("Yerleşik ön ayarlar değiştirilemez; düzenlemek için kopyası oluşturuldu."));
        }
        OpenEditor(target);
    }

    private void OpenEditor(Preset target)
    {
        var page = new SettingsViewModel(_services, _nav, Loc.T("Ön ayar: {0}", target.Name),
            Loc.T("Bu ön ayarı kullanan yeni dosyalara uygulanır"), () => target.Settings, null,
            () =>
            {
                _services.Presets.Update(target);
                OnPropertyChanged(nameof(SummaryText));
                OnPropertyChanged(nameof(SpecRows));
                _presetsChanged();
            }, preset: target);
        _nav.Navigate(page);
    }

    public void SaveMeta()
    {
        if (Selected is not { BuiltIn: false } p) return;
        if (string.IsNullOrWhiteSpace(p.Name)) p.Name = Loc.T("Adsız ön ayar");
        if (string.IsNullOrWhiteSpace(p.Group)) p.Group = Loc.T("Özel");
        _services.Presets.Update(p);
        PresetsView.Refresh();
        OnPropertyChanged(nameof(Selected));
        _presetsChanged();
    }

    [RelayCommand]
    private void Export()
    {
        if (Selected is null) return;
        var dlg = new SaveFileDialog { FileName = Selected.Name + ".ffpreset.json", Filter = Loc.T("Ön ayar|*.json") };
        if (dlg.ShowDialog() != true) return;
        File.WriteAllText(dlg.FileName, JsonSerializer.Serialize(Selected, Json.Options));
    }

    [RelayCommand]
    private void Import()
    {
        var dlg = new OpenFileDialog { Filter = Loc.T("Ön ayar|*.json"), Multiselect = true };
        if (dlg.ShowDialog() != true) return;
        string? last = null;
        foreach (var f in dlg.FileNames)
        {
            try
            {
                var p = JsonSerializer.Deserialize<Preset>(File.ReadAllText(f), Json.Options);
                if (p is null) continue;
                p.Id = Guid.NewGuid().ToString("N");
                last = _services.Presets.Add(p).Id;
            }
            catch (JsonException) { _nav.ShowBanner(Path.GetFileName(f) + Loc.T(" okunamadı."), BannerKind.Warning); }
        }
        Reload(last);
    }
}

/// <summary>Geçmiş ekranındaki bir satır: kalıcı kaydı okunur metinlere çevirir.</summary>
public sealed class HistoryItemViewModel(HistoryEntry entry)
{
    public HistoryEntry Entry { get; } = entry;
    public string FileName => Path.GetFileName(Entry.SourcePath) + (Entry.Parts is { Count: > 1 } parts ? Loc.T(" + {0} dosya", parts.Count - 1) : "");
    public string SourcePath => Entry.Parts is { Count: > 1 } parts ? string.Join(Environment.NewLine, parts) : Entry.SourcePath;
    public string? OutputPath => Entry.OutputPath;
    public bool HasOutputPath => !string.IsNullOrWhiteSpace(Entry.OutputPath);
    public string PresetName => Entry.PresetName;
    public bool HasCommand => !string.IsNullOrEmpty(Entry.Command);
    public string Command => string.IsNullOrEmpty(Entry.Command) ? Loc.T("Bu dosya için FFmpeg çalıştırılmadı.") : Entry.Command;
    public bool HasLog => !string.IsNullOrWhiteSpace(Entry.Log);
    public string LogText => Entry.Log;
    public bool HasError => Entry.Status == JobStatus.Failed && !string.IsNullOrWhiteSpace(Entry.Error);
    public string? ErrorText => Entry.Error;

    public string StatusKind => Entry.Status switch
    {
        JobStatus.Completed => "done",
        JobStatus.Failed => "err",
        _ => "skip"
    };

    public string StatusLabel => Entry.Status switch
    {
        JobStatus.Completed => Loc.T("Bitti"),
        JobStatus.Failed => Loc.T("Sorun var"),
        JobStatus.Canceled => Loc.T("İptal edildi"),
        JobStatus.Skipped => Loc.T("Atlandı"),
        _ => Entry.Status.ToString()
    };

    public string WhenText => Entry.FinishedAt.Date == DateTime.Today
        ? Loc.T("bugün ") + Entry.FinishedAt.ToString("HH:mm", Loc.Culture)
        : Entry.FinishedAt.ToString("d MMM HH:mm", Loc.Culture);

    public string WhenFullText => Entry.FinishedAt.ToString("d MMMM yyyy, HH:mm", Loc.Culture);

    public string? ElapsedText => Entry.ElapsedSeconds > 0
        ? Format.Duration(TimeSpan.FromSeconds(Entry.ElapsedSeconds))
        : null;

    public string? SizeComparisonText
    {
        get
        {
            if (Entry.SourceBytes <= 0 || Entry.OutputBytes <= 0) return null;
            var change = (Entry.OutputBytes / (double)Entry.SourceBytes - 1) * 100;
            return $"{Format.Bytes(Entry.SourceBytes)} → {Format.Bytes(Entry.OutputBytes)} ({(change <= 0 ? "−" : "+")}{Math.Abs(change):0}%)";
        }
    }

    public string DetailText
    {
        get
        {
            if (Entry.Status != JobStatus.Completed) return Entry.Error ?? StatusLabel;
            var took = Entry.ElapsedSeconds > 0 ? Loc.T("{0} sürdü", Format.Duration(TimeSpan.FromSeconds(Entry.ElapsedSeconds))) : "";
            if (Entry.SourceBytes <= 0 || Entry.OutputBytes <= 0) return took;
            var change = (Entry.OutputBytes / (double)Entry.SourceBytes - 1) * 100;
            return $"{took} · {Format.Bytes(Entry.OutputBytes)} ({(change <= 0 ? "−" : "+")}{Math.Abs(change):0}%)";
        }
    }

    public bool Matches(string query)
    {
        foreach (var word in query.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var hit = FileName.Contains(word, StringComparison.CurrentCultureIgnoreCase)
                || PresetName.Contains(word, StringComparison.CurrentCultureIgnoreCase)
                || SourcePath.Contains(word, StringComparison.CurrentCultureIgnoreCase)
                || (OutputPath?.Contains(word, StringComparison.CurrentCultureIgnoreCase) ?? false)
                || StatusLabel.Contains(word, StringComparison.CurrentCultureIgnoreCase);
            if (!hit) return false;
        }
        return true;
    }
}

/// <summary>
/// Biten, iptal edilen ve sorunlu işlerin kalıcı kaydı (history.json). Kuyruktan temizlenen ya da önceki
/// oturumlarda biten dosyalar da burada durur; komut ve günlükle birlikte.
/// </summary>
public sealed partial class HistoryViewModel : ObservableObject, ISearchable
{
    private readonly AppServices _services;
    private readonly INavigator _nav;
    private readonly Func<HistoryEntry, Task<bool>> _requeue;

    /// <param name="requeue">Kaydı kuyruğa ekler; eklenemediyse nedenini kendisi bildirir ve false döner.</param>
    public HistoryViewModel(AppServices services, INavigator nav, Func<HistoryEntry, Task<bool>> requeue)
    {
        _services = services;
        _nav = nav;
        _requeue = requeue;
        Filters =
        [
            new("all", Loc.T("Tümü")),
            new("done", Loc.T("Bitti")),
            new("err", Loc.T("Sorunlu")),
            new("other", Loc.T("Diğer"))
        ];
        _selectedFilter = Filters[0];
        // Kayıtlar motorun iş parçacığından eklenir
        services.History.Changed += () =>
        {
            if (Application.Current?.Dispatcher is { } d) d.BeginInvoke(Refresh);
            else Refresh();
        };
        Refresh();
    }

    public ObservableCollection<HistoryItemViewModel> Items { get; } = [];
    public IReadOnlyList<FilterOption> Filters { get; }

    [ObservableProperty] private FilterOption _selectedFilter;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasSelection))]
    private HistoryItemViewModel? _selected;
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private string _summaryText = "";
    [ObservableProperty] private bool _isEmpty = true;
    [ObservableProperty] private bool _hasHistory;
    [ObservableProperty] private bool _hasNoHistory = true;
    [ObservableProperty] private bool _hasNoMatches;

    public string SearchPlaceholder => Loc.T("Geçmişte ara");
    public bool HasSelection => Selected is not null;
    public string NoMatchesText => !string.IsNullOrWhiteSpace(SearchText)
        ? Loc.T("“{0}” ile eşleşen kayıt bulunamadı.", SearchText.Trim())
        : Loc.T("Bu süzgeçte kayıt yok.");

    partial void OnSelectedFilterChanged(FilterOption value) => Refresh();

    partial void OnSearchTextChanged(string value)
    {
        Refresh();
        _nav.SyncSearch();
    }

    [RelayCommand]
    private void ClearFilters()
    {
        SearchText = "";
        SelectedFilter = Filters[0];
    }

    private bool PassesStatusFilter(HistoryEntry e) => SelectedFilter.Key switch
    {
        "done" => e.Status == JobStatus.Completed,
        "err" => e.Status == JobStatus.Failed,
        "other" => e.Status is JobStatus.Canceled or JobStatus.Skipped,
        _ => true
    };

    public void Refresh()
    {
        var keep = Selected?.Entry.Id;
        var all = _services.History.Entries;
        var query = SearchText.Trim();

        Filters[0].Count = all.Count;
        Filters[1].Count = all.Count(e => e.Status == JobStatus.Completed);
        Filters[2].Count = all.Count(e => e.Status == JobStatus.Failed);
        Filters[3].Count = all.Count(e => e.Status is JobStatus.Canceled or JobStatus.Skipped);

        Items.Clear();
        foreach (var e in all)
        {
            if (!PassesStatusFilter(e)) continue;
            var item = new HistoryItemViewModel(e);
            if (query.Length == 0 || item.Matches(query)) Items.Add(item);
        }
        Selected = Items.FirstOrDefault(i => i.Entry.Id == keep) ?? Items.FirstOrDefault();
        IsEmpty = Items.Count == 0;
        HasHistory = all.Count > 0;
        HasNoHistory = all.Count == 0;
        HasNoMatches = all.Count > 0 && Items.Count == 0;
        OnPropertyChanged(nameof(NoMatchesText));

        var done = all.Where(e => e.Status == JobStatus.Completed).ToList();
        var saved = _services.History.SavedBytes;
        SummaryText = all.Count == 0
            ? Loc.T("Biten, iptal edilen ve sorunlu dönüştürmeler burada birikir.")
            : Loc.T("{0} kayıt · {1} tanesi başarılı", all.Count, done.Count) + (saved > 0 ? Loc.T(" · toplam {0} yer kazanıldı", Format.Bytes(saved)) : "");
    }

    [RelayCommand]
    private void CopyCommandOnly()
    {
        if (Selected is not { HasCommand: true } item) return;
        try
        {
            Clipboard.SetText(item.Entry.Command);
            _nav.ShowBanner(Loc.T("Komut panoya kopyalandı."), BannerKind.Success);
        }
        catch (System.Runtime.InteropServices.COMException) { }
    }

    [RelayCommand]
    private void CopyLog()
    {
        if (Selected is null) return;
        try
        {
            Clipboard.SetText(Selected.Command + Environment.NewLine + Environment.NewLine + Selected.LogText);
            _nav.ShowBanner(Loc.T("Komut ve günlük panoya kopyalandı."), BannerKind.Success);
        }
        catch (System.Runtime.InteropServices.COMException) { }
    }

    [RelayCommand]
    private void OpenOutput()
    {
        var path = Selected?.Entry.OutputPath;
        if (path is not null && File.Exists(path))
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        else if (path is not null && Path.GetDirectoryName(path) is { } dir && Directory.Exists(dir))
            Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
        else
            _nav.ShowBanner(Loc.T("Çıktı dosyası artık yerinde değil."), BannerKind.Info);
    }

    [RelayCommand]
    private void OpenSource()
    {
        var path = Selected?.Entry.SourcePath;
        if (path is not null && File.Exists(path))
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        else if (path is not null && Path.GetDirectoryName(path) is { } dir && Directory.Exists(dir))
            Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
        else
            _nav.ShowBanner(Loc.T("Kaynak dosya artık yerinde değil."), BannerKind.Info);
    }

    /// <summary>Kaynağı, dönüştürüldüğü ön ayarla (dosyaya özel ayarları varsa onlarla) yeniden kuyruğa ekler.</summary>
    [RelayCommand]
    private async Task Requeue()
    {
        if (Selected is not { } item) return;
        if (!File.Exists(item.Entry.SourcePath))
        {
            _nav.ShowBanner(Loc.T("Kaynak dosya artık yerinde değil."), BannerKind.Warning);
            return;
        }
        if (!await _requeue(item.Entry)) return;
        var presetGone = item.Entry.Settings is null && _services.Presets.Find(item.Entry.PresetId) is null;
        _nav.ShowBanner(Loc.T("“{0}” kuyruğa eklendi.", item.FileName)
                        + (presetGone ? " " + Loc.T("“{0}” ön ayarı artık yok; varsayılan ön ayar kullanılacak.", item.PresetName) : ""),
            presetGone ? BannerKind.Warning : BannerKind.Success, Loc.T("Kuyruğa git"), () => _nav.NavigateByKey("queue"));
    }

    [RelayCommand]
    private void Remove()
    {
        if (Selected is { } item) _services.History.Remove(item.Entry);
    }

    [RelayCommand]
    private void Clear()
    {
        var count = _services.History.Entries.Count;
        if (count == 0) return;
        _nav.ShowBanner(Loc.T("Geçmişteki {0} kayıt silinsin mi? Çıktı dosyalarına dokunulmaz.", count), BannerKind.Warning, Loc.T("Geçmişi temizle"),
            () => _services.History.Clear());
    }
}

/// <summary>Ayarlar sayfasındaki klavye kısayolu satırı.</summary>
public sealed record ShortcutItem(string Keys, string Description);

/// <summary>Uygulama ayarları: FFmpeg yeri, algılanan kodlayıcılar, varsayılan ön ayar.</summary>
public sealed partial class AppSettingsViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly INavigator _nav;
    private readonly Action _ffmpegChanged;
    private readonly Action _trayChanged;

    public AppSettingsViewModel(AppServices services, INavigator nav, Action ffmpegChanged, Action? trayChanged = null)
    {
        _services = services;
        _nav = nav;
        _ffmpegChanged = ffmpegChanged;
        _trayChanged = trayChanged ?? (() => { });
        services.EncodersChanged += () => Application.Current?.Dispatcher.BeginInvoke(Refresh);
        _ = LoadVersionAsync();
    }

    public string FFmpegPath => _services.Locator.FFmpeg ?? Loc.T("Bulunamadı");
    public string FFprobePath => _services.Locator.FFprobe ?? Loc.T("Bulunamadı");
    public bool Missing => !_services.Locator.IsAvailable;
    public string HardwareSummary => _services.HardwareSummary;
    public IEnumerable<string> Encoders => _services.Encoders.Available
        .Where(e => e.Contains("nvenc") || e.Contains("qsv") || e.Contains("amf") || e is "libx264" or "libx265" or "libsvtav1" or "libaom-av1" or "libvpx-vp9" or "prores_ks" or "ffv1")
        .OrderBy(e => e);
    public bool HasEncoders => Encoders.Any();
    public bool CanMeasureVmaf => _services.Encoders.CanMeasureVmaf;
    public bool ShowVmafStatus => _services.EncodersDetected && !Missing;
    public string VmafStatusText => CanMeasureVmaf
        ? Loc.T("VMAF ölçümü (libvmaf) hazır")
        : Loc.T("VMAF ölçümü (libvmaf) yok");
    public string DataFolder => _services.Store.Folder;
    /// <summary>Uygulama klasörüne yazılamadığında (salt okunur konum) verilerin neden başka yerde durduğunu söyler.</summary>
    public string? DataFolderNote => AppPaths.IsPortable ? null
        : Loc.T("Uygulamanın klasörüne yazılamıyor; veriler bu yüzden burada tutuluyor. Uygulamayı yazılabilir bir klasöre taşırsanız her şey kendi klasöründe durur.");

    public IReadOnlyList<ShortcutItem> Shortcuts { get; } =
    [
        new("Ctrl+1 – 5", Loc.T("Sekmeler arasında geç")),
        new("Ctrl+K / Ctrl+F", Loc.T("Arama kutusuna odaklan (Esc ile temizle)")),
        new("Alt+← / Esc", Loc.T("Alt sayfalardan geri dön")),
        new("Ctrl+O", Loc.T("Kuyruğa dosya ekle")),
        new("Ctrl+Enter", Loc.T("Seçili dosyaları hemen dönüştür")),
        new("Ctrl+D", Loc.T("Kuyrukta ayrıntı panelini aç veya kapat")),
        new("Ctrl+P", Loc.T("Seçili dosya için Önizleme aç")),
        new("Ctrl+E", Loc.T("Seçili dosyayı eskisiyle karşılaştır")),
        new("Ctrl+M", Loc.T("Seçili dosyaları birleştir")),
        new("Alt+↑ / ↓", Loc.T("Seçili dosyaları kuyrukta taşı")),
        new("Del", Loc.T("Seçili satırı kuyruktan veya geçmişten kaldır")),
        new(Loc.T("Boşluk (basılı)"), Loc.T("Önizlemede kaynak ve çıktıyı karşılaştır")),
        new("← / →  ·  , / .", Loc.T("Önizlemede çizgiyi kaydır veya zamana atla"))
    ];

    [ObservableProperty] private string _version = "";

    // ---- görünüm
    public IReadOnlyList<OptionItem> ThemeOptions { get; } =
    [
        new(Loc.T("Koyu"), ThemeChoice.Dark),
        new(Loc.C("tema", "Açık"), ThemeChoice.Light),
        new(Loc.T("Windows ile aynı"), ThemeChoice.System)
    ];

    /// <summary>Seçilir seçilmez uygulanır ve kaydedilir; pencere yeniden açılmaz.</summary>
    public OptionItem? SelectedTheme
    {
        get => ThemeOptions.FirstOrDefault(o => Equals(o.Value, _services.Settings.Theme));
        set
        {
            if (value?.Value is not ThemeChoice choice || choice == _services.Settings.Theme) return;
            _services.Settings.Theme = choice;
            _services.SaveSettings();
            AppTheme.Apply(choice);
            OnPropertyChanged();
        }
    }

    // ---- dil
    public IReadOnlyList<OptionItem> LanguageOptions { get; } =
    [
        new(Loc.T("Windows ile aynı"), AppLanguage.System),
        new("Türkçe", AppLanguage.Turkish),
        new("English", AppLanguage.English)
    ];

    /// <summary>Kaydedilir; ekranlar ve listeler açılışta kurulduğu için uygulama yeniden açılınca geçerli olur.</summary>
    public OptionItem? SelectedLanguage
    {
        get => LanguageOptions.FirstOrDefault(o => Equals(o.Value, _services.Settings.Language));
        set
        {
            if (value?.Value is not AppLanguage language || language == _services.Settings.Language) return;
            _services.Settings.Language = language;
            _services.SaveSettings();
            OnPropertyChanged();
            OnPropertyChanged(nameof(LanguageNote));
        }
    }

    /// <summary>
    /// Seçilen dil o an çalışan dilden farklıysa yeniden açmak gerektiğini söyler; yoksa boş. İki dilde birden
    /// yazılır: dili yeni değiştiren kişi arayüzün o anki dilini okuyamıyor olabilir.
    /// </summary>
    public string LanguageNote => Loc.Resolve(_services.Settings.Language) == Loc.Language
        ? ""
        : "Dil, uygulama yeniden açılınca değişir. · The language changes when the app is reopened.";

    // ---- Dosya Gezgini'ndeki sağ tık satırı
    public bool ExplorerMenuOn
    {
        get => _services.Explorer.State == ExplorerMenuState.On;
        set
        {
            try
            {
                if (value) _services.Explorer.Register();
                else _services.Explorer.Unregister();
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
            {
                _nav.ShowBanner(Loc.T("Sağ tık menüsü değiştirilemedi: ") + ex.Message, BannerKind.Warning);
            }
            OnPropertyChanged();
            OnPropertyChanged(nameof(ExplorerMenuNote));
        }
    }

    /// <summary>Kayıt başka bir kopyayı gösteriyorsa bunu söyler; yoksa boş.</summary>
    public string ExplorerMenuNote => _services.Explorer.State == ExplorerMenuState.Stale
        ? Loc.T("Menü şu an başka bir kopyaya bağlı ({0}). Anahtarı açarsanız bu kopyaya bağlanır.", _services.Explorer.RegisteredExe)
        : "";

    public string AppVersion { get; } = "FFmpeg Batch GUI " + (typeof(AppSettingsViewModel).Assembly
        .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
        .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion.Split('+')[0] ?? "");

    // ---- sistem tepsisi
    public bool ShowTrayIcon
    {
        get => _services.Settings.TrayIcon;
        set => SetTray(_services.Settings.TrayIcon != value, () => _services.Settings.TrayIcon = value);
    }

    public bool MinimizeToTray
    {
        get => _services.Settings.MinimizeToTray;
        set => SetTray(_services.Settings.MinimizeToTray != value, () => _services.Settings.MinimizeToTray = value);
    }

    public bool CloseToTray
    {
        get => _services.Settings.CloseToTray;
        set => SetTray(_services.Settings.CloseToTray != value, () => _services.Settings.CloseToTray = value);
    }

    private void SetTray(bool changed, Action apply, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (!changed) return;
        apply();
        _services.SaveSettings();
        OnPropertyChanged(name);
        _trayChanged();
    }

    // ---- FFmpeg'i uygulama içinden indirme
    private CancellationTokenSource? _download;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanDownload))] private bool _isDownloading;
    [ObservableProperty] private string _downloadText = "";
    [ObservableProperty] private double _downloadPercent;
    [ObservableProperty] private bool _downloadSizeKnown;
    public bool CanDownload => !IsDownloading;
    public string DownloadLabel => Missing ? Loc.T("FFmpeg'i indir ve kur") : Loc.T("FFmpeg'i güncelle");

    [RelayCommand]
    private async Task DownloadFFmpeg()
    {
        if (IsDownloading) return;
        if (_services.Engine.IsRunning)
        {
            _nav.ShowBanner(Loc.T("Dönüştürme sürerken FFmpeg değiştirilemez. Kuyruğun bitmesini bekleyin ya da durdurun."), BannerKind.Info);
            return;
        }

        _download = new CancellationTokenSource();
        IsDownloading = true;
        DownloadPercent = 0;
        DownloadSizeKnown = false;
        DownloadText = Loc.T("Bağlanılıyor…");
        // Progress<T> oluşturulduğu iş parçacığına (arayüz) geri döner.
        var progress = new Progress<InstallProgress>(p =>
        {
            DownloadSizeKnown = p.Fraction is not null;
            DownloadPercent = (p.Fraction ?? 0) * 100;
            DownloadText = p.BytesDone > 0
                ? p.BytesTotal > 0 ? $"{p.Stage}: {Format.Bytes(p.BytesDone)} / {Format.Bytes(p.BytesTotal)}" : $"{p.Stage}: {Format.Bytes(p.BytesDone)}"
                : p.Stage + "…";
        });
        try
        {
            var result = await _services.InstallFFmpegAsync(progress, _download.Token);
            if (result.Ok)
            {
                Refresh();
                _ffmpegChanged();
                _nav.ShowBanner(result.Message, BannerKind.Success);
            }
            else if (!result.Canceled) _nav.ShowBanner(result.Message, BannerKind.Warning);
        }
        finally
        {
            IsDownloading = false;
            DownloadText = "";
            _download.Dispose();
            _download = null;
        }
    }

    [RelayCommand] private void CancelDownload() => _download?.Cancel();

    private async Task LoadVersionAsync()
    {
        if (_services.Locator.FFmpeg is not { } ff) { Version = ""; return; }
        try
        {
            var (_, stdout, _) = await ProcessRunner.CaptureAsync(ff, ["-hide_banner", "-version"], CancellationToken.None, TimeSpan.FromSeconds(10));
            Version = stdout.Split('\n').FirstOrDefault()?.Trim() ?? "";
        }
        catch (Exception) { Version = ""; }
    }

    private void Refresh()
    {
        OnPropertyChanged(string.Empty);
        _ = LoadVersionAsync();
    }

    [RelayCommand]
    private async Task BrowseFFmpeg()
    {
        var dlg = new OpenFolderDialog { Title = Loc.T("ffmpeg.exe ve ffprobe.exe'nin bulunduğu klasörü seçin (genellikle …\\bin)") };
        if (dlg.ShowDialog() != true) return;
        var dir = dlg.FolderName;
        var ff = Path.Combine(dir, "ffmpeg.exe");
        var fp = Path.Combine(dir, "ffprobe.exe");
        if (!File.Exists(ff) && File.Exists(Path.Combine(dir, "bin", "ffmpeg.exe")))
        {
            ff = Path.Combine(dir, "bin", "ffmpeg.exe");
            fp = Path.Combine(dir, "bin", "ffprobe.exe");
        }
        if (!File.Exists(ff) || !File.Exists(fp))
        {
            _nav.ShowBanner(Loc.T("Bu klasörde ffmpeg.exe ve ffprobe.exe yok."), BannerKind.Warning);
            return;
        }
        _services.Settings.FFmpegPath = ff;
        _services.Settings.FFprobePath = fp;
        _services.SaveSettings();
        Refresh();
        _ffmpegChanged();
        await _services.DetectEncodersAsync();
    }

    [RelayCommand] private Task Redetect() => _services.DetectEncodersAsync();

    [RelayCommand]
    private void OpenLink(string url) => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });

    [RelayCommand]
    private void OpenDataFolder() => Process.Start(new ProcessStartInfo(DataFolder) { UseShellExecute = true });
}
