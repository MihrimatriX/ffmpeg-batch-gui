using FFmpegBatchGui.Core.Models;
using FFmpegBatchGui.Core.Presets;
using FFmpegBatchGui.Core.Probing;
using FFmpegBatchGui.Core.Processes;
using FFmpegBatchGui.Core.Queue;
using FFmpegBatchGui.Core.Transcoding;

namespace FFmpegBatchGui.App.Services;

/// <summary>Kompozisyon kökü: tüm servisler tek yerde oluşturulur (DI kapsayıcısına gerek yok).</summary>
public sealed class AppServices : IDisposable
{
    public JsonStore Store { get; }
    public AppSettings Settings { get; }
    public PresetLibrary Presets { get; }
    public FFmpegLocator Locator { get; }
    public MediaProbe Probe { get; }
    public BatchEngine Engine { get; }
    public HistoryStore History { get; }
    public WatchFolderService Watch { get; } = new();
    public EncoderCatalog Encoders { get; private set; } = EncoderCatalog.SoftwareOnly;
    public bool EncodersDetected { get; private set; }

    public event Action? EncodersChanged;

    /// <param name="store">Testler için: veriler %AppData% yerine verilen klasöre yazılır.</param>
    public AppServices(JsonStore? store = null)
    {
        Store = store ?? new JsonStore();
        Settings = Store.Load("settings.json", () => new AppSettings());
        Presets = new PresetLibrary(Store);
        Locator = new FFmpegLocator(() => Settings.FFmpegPath, () => Settings.FFprobePath);
        Probe = new MediaProbe(Locator);
        Engine = new BatchEngine(Locator, Probe, () => Encoders);
        History = new HistoryStore(Store);
        Engine.JobFinished += job => History.Add(job);
    }

    public async Task DetectEncodersAsync()
    {
        if (Locator.FFmpeg is not { } ffmpeg) return;
        try
        {
            Encoders = await EncoderCatalog.DetectAsync(ffmpeg, CancellationToken.None);
            EncodersDetected = true;
        }
        catch (Exception)
        {
            Encoders = EncoderCatalog.SoftwareOnly;
        }
        EncodersChanged?.Invoke();
    }

    public string HardwareSummary
    {
        get
        {
            if (Locator.FFmpeg is null) return "FFmpeg bulunamadı";
            if (!EncodersDetected) return "Kodlayıcılar algılanıyor…";
            var hw = new List<string>();
            if (Encoders.Available.Any(e => e.EndsWith("_nvenc", StringComparison.Ordinal))) hw.Add("NVENC");
            if (Encoders.Available.Any(e => e.EndsWith("_qsv", StringComparison.Ordinal))) hw.Add("Quick Sync");
            if (Encoders.Available.Any(e => e.EndsWith("_amf", StringComparison.Ordinal))) hw.Add("AMF");
            return hw.Count == 0 ? "Yalnızca işlemci kodlayıcıları" : string.Join(" · ", hw);
        }
    }

    public void SaveSettings() => Store.Save("settings.json", Settings);

    public void Dispose()
    {
        Watch.Dispose();
        SaveSettings();
    }
}
