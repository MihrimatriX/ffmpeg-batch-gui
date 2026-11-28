using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FFmpegBatchGui.App.Services;
using FFmpegBatchGui.Core.Models;
using FFmpegBatchGui.Core.Processes;
using Microsoft.Win32;

namespace FFmpegBatchGui.App.ViewModels;

/// <summary>Ön ayar kütüphanesi: listele, çoğalt, düzenle, sil, içe/dışa aktar.</summary>
public sealed partial class PresetsViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly INavigator _nav;
    private readonly Action _presetsChanged;

    public PresetsViewModel(AppServices services, INavigator nav, Action presetsChanged)
    {
        _services = services;
        _nav = nav;
        _presetsChanged = presetsChanged;
        Reload();
    }

    public ObservableCollection<Preset> Presets { get; } = [];

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsEditable), nameof(IsDefault), nameof(SummaryText))]
    private Preset? _selected;

    public bool IsEditable => Selected is { BuiltIn: false };
    public bool IsDefault => Selected?.Id == _services.Settings.DefaultPresetId;

    public string SummaryText
    {
        get
        {
            if (Selected?.Settings is not { } s) return "";
            var video = s.Video.Codec switch
            {
                VideoCodec.None => "Video yok",
                VideoCodec.Copy => "Video kopyalanır",
                _ => $"{s.Video.Codec}" + (s.Video.RateControl switch
                {
                    RateControl.ConstantQuality => $", kalite {s.Video.Quality}",
                    RateControl.AverageBitrate => $", {s.Video.BitrateKbps} kbps",
                    _ => $", en fazla {s.Video.TargetSizeMb} MB"
                }) + (s.Picture.MaxHeight is int h ? $", en fazla {h}p" : "")
            };
            var audio = s.Audio.Codec switch
            {
                AudioCodec.None => "ses yok",
                AudioCodec.Copy => "ses kopyalanır",
                _ => $"{s.Audio.Codec} {s.Audio.BitrateKbps} kbps" + (s.Audio.Normalize ? $", {s.Audio.TargetLufs} LUFS" : "")
            };
            return $"{s.Container.ToString().ToUpperInvariant()} · {video} · {audio}";
        }
    }

    private void Reload(string? selectId = null)
    {
        Presets.Clear();
        foreach (var p in _services.Presets.All) Presets.Add(p);
        Selected = Presets.FirstOrDefault(p => p.Id == (selectId ?? Selected?.Id)) ?? Presets.FirstOrDefault();
        _presetsChanged();
    }

    [RelayCommand]
    private void Duplicate()
    {
        if (Selected is null) return;
        var copy = _services.Presets.Add(Selected.Clone(Selected.Name + " (kopya)"));
        Reload(copy.Id);
    }

    [RelayCommand]
    private void Delete()
    {
        if (Selected is not { BuiltIn: false } p) return;
        _services.Presets.Remove(p);
        Reload();
    }

    [RelayCommand]
    private void MakeDefault()
    {
        if (Selected is null) return;
        _services.Settings.DefaultPresetId = Selected.Id;
        _services.SaveSettings();
        OnPropertyChanged(nameof(IsDefault));
        _nav.ShowBanner($"Yeni eklenen dosyalar artık “{Selected.Name}” ile gelecek.", BannerKind.Success);
    }

    [RelayCommand]
    private void Edit()
    {
        if (Selected is null) return;
        var target = Selected;
        if (target.BuiltIn)
        {
            target = _services.Presets.Add(target.Clone(target.Name + " (benim)"));
            Reload(target.Id);
            _nav.ShowBanner("Yerleşik ön ayarlar değiştirilemez; düzenlemek için kopyası oluşturuldu.");
        }
        var page = new SettingsViewModel(_services, _nav, $"Ön ayar: {target.Name}",
            "Bu ön ayarı kullanan yeni dosyalara uygulanır", () => target.Settings, null,
            () => _services.Presets.Update(target), preset: target);
        _nav.Navigate(page);
    }

    public void SaveMeta()
    {
        if (Selected is { BuiltIn: false } p) _services.Presets.Update(p);
        _presetsChanged();
    }

    [RelayCommand]
    private void Export()
    {
        if (Selected is null) return;
        var dlg = new SaveFileDialog { FileName = Selected.Name + ".ffpreset.json", Filter = "Ön ayar|*.json" };
        if (dlg.ShowDialog() != true) return;
        File.WriteAllText(dlg.FileName, JsonSerializer.Serialize(Selected, Json.Options));
    }

    [RelayCommand]
    private void Import()
    {
        var dlg = new OpenFileDialog { Filter = "Ön ayar|*.json", Multiselect = true };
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
            catch (JsonException) { _nav.ShowBanner(Path.GetFileName(f) + " okunamadı.", BannerKind.Warning); }
        }
        Reload(last);
    }
}

/// <summary>Biten, iptal edilen ve hatalı işler; günlük ve komutla.</summary>
public sealed partial class HistoryViewModel : ObservableObject
{
    public HistoryViewModel(ObservableCollection<JobViewModel> jobs)
    {
        Jobs = jobs;
        View = new System.Windows.Data.ListCollectionView(jobs) { Filter = o => o is JobViewModel j && j.Job.IsFinished };
    }

    public ObservableCollection<JobViewModel> Jobs { get; }
    public System.ComponentModel.ICollectionView View { get; }
    [ObservableProperty] private JobViewModel? _selected;

    public void Refresh() => View.Refresh();

    [RelayCommand]
    private void CopyLog()
    {
        if (Selected is null) return;
        try { Clipboard.SetText(Selected.Command + Environment.NewLine + Environment.NewLine + Selected.LogText); }
        catch (System.Runtime.InteropServices.COMException) { }
    }
}

/// <summary>Uygulama ayarları: FFmpeg yeri, algılanan kodlayıcılar, varsayılan ön ayar.</summary>
public sealed partial class AppSettingsViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly INavigator _nav;
    private readonly Action _ffmpegChanged;

    public AppSettingsViewModel(AppServices services, INavigator nav, Action ffmpegChanged)
    {
        _services = services;
        _nav = nav;
        _ffmpegChanged = ffmpegChanged;
        services.EncodersChanged += () => Application.Current?.Dispatcher.BeginInvoke(Refresh);
        _ = LoadVersionAsync();
    }

    public string FFmpegPath => _services.Locator.FFmpeg ?? "Bulunamadı";
    public string FFprobePath => _services.Locator.FFprobe ?? "Bulunamadı";
    public bool Missing => !_services.Locator.IsAvailable;
    public string HardwareSummary => _services.HardwareSummary;
    public IEnumerable<string> Encoders => _services.Encoders.Available
        .Where(e => e.Contains("nvenc") || e.Contains("qsv") || e.Contains("amf") || e is "libx264" or "libx265" or "libsvtav1" or "libvpx-vp9" or "prores_ks" or "ffv1")
        .OrderBy(e => e);
    public string DataFolder => _services.Store.Folder;

    [ObservableProperty] private string _version = "";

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
        var dlg = new OpenFolderDialog { Title = "ffmpeg.exe ve ffprobe.exe'nin bulunduğu klasörü seçin (genellikle …\\bin)" };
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
            _nav.ShowBanner("Bu klasörde ffmpeg.exe ve ffprobe.exe yok.", BannerKind.Warning);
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
