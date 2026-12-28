using System.Net.Http;
using System.Reflection;
using FFmpegBatchGui.App.Infrastructure;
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
    /// <summary>Uygulamanın kendi dosyaları ve küçülmeyen kaynaklar; oturumlar arasında hatırlanır.</summary>
    public FileLedger Ledger { get; }
    public WatchFolderService Watch { get; }
    /// <summary>Dosya Gezgini'ndeki sağ tık satırı. Testler kendi kayıt defteri köküyle değiştirir.</summary>
    public ExplorerMenu Explorer { get; init; } = new();
    public EncoderCatalog Encoders { get; private set; } = EncoderCatalog.SoftwareOnly;
    public bool EncodersDetected { get; private set; }

    public event Action? EncodersChanged;

    /// <summary>Çalışan sürüm (0.1.80); elle derlenen kopyada 0.1.0.</summary>
    public static string Version { get; } = typeof(AppServices).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "";

    /// <param name="store">Testler için: veriler %AppData% yerine verilen klasöre yazılır.</param>
    public AppServices(JsonStore? store = null)
    {
        Store = store ?? new JsonStore();
        Settings = Store.Load("settings.json", () => new AppSettings());
        Presets = new PresetLibrary(Store);
        Locator = new FFmpegLocator(() => Settings.FFmpegPath, () => Settings.FFprobePath);
        Probe = new MediaProbe(Locator);
        Ledger = new FileLedger(Store);
        Engine = new BatchEngine(Locator, Probe, () => Encoders) { Ledger = Ledger };
        Watch = new WatchFolderService(ignore: Engine.IsOwnFile, store: Store);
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
            if (Locator.FFmpeg is null) return Loc.T("FFmpeg bulunamadı");
            if (!EncodersDetected) return Loc.T("Kodlayıcılar algılanıyor…");
            var hw = new List<string>();
            if (Encoders.Available.Any(e => e.EndsWith("_nvenc", StringComparison.Ordinal))) hw.Add("NVENC");
            if (Encoders.Available.Any(e => e.EndsWith("_qsv", StringComparison.Ordinal))) hw.Add("Quick Sync");
            if (Encoders.Available.Any(e => e.EndsWith("_amf", StringComparison.Ordinal))) hw.Add("AMF");
            return hw.Count == 0 ? Loc.T("Yalnızca işlemci kodlayıcıları") : string.Join(" · ", hw);
        }
    }

    /// <summary>
    /// FFmpeg'i indirip kullanıcı klasörüne kurar ve ayarı o kopyaya çevirir. Ayar en öncelikli arama yeridir:
    /// yalnızca temizlenseydi, uygulamanın yanındaki ya da elle seçilmiş eski bir kopya kullanılmaya devam eder,
    /// indirme "başarılı" görünür ama hiçbir şey değişmezdi.
    /// </summary>
    public async Task<InstallResult> InstallFFmpegAsync(IProgress<InstallProgress>? progress, CancellationToken ct)
    {
        using var http = new HttpClient();
        // GitHub adsız istemcileri reddeder; kişisel bilgi içermeyen genel bir ad gönderilir.
        http.DefaultRequestHeaders.UserAgent.ParseAdd("FFmpegBatchGui");
        var result = await new FFmpegInstaller(http).InstallAsync(FFmpegInstaller.DefaultFolder, progress, ct);
        if (!result.Ok) return result;

        Settings.FFmpegPath = result.FFmpegPath ?? "";
        Settings.FFprobePath = result.FFprobePath ?? "";
        SaveSettings();
        await DetectEncodersAsync();
        return result;
    }

    public void SaveSettings() => Store.Save("settings.json", Settings);

    public void Dispose()
    {
        Watch.Dispose();
        Ledger.Dispose();
        SaveSettings();
    }
}
