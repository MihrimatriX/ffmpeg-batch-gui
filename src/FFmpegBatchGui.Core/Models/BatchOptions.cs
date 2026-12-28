namespace FFmpegBatchGui.Core.Models;

/// <summary>
/// Çıktının yeri. <see cref="ReplaceSource"/>: çıktı kaynağın klasörüne, kaynağın adıyla yazılır ve orijinal
/// kenara çekilir (arşivi yerinde küçültmek için). Yeni üyeler sona eklenir.
/// </summary>
public enum DestinationMode { BesideSource, SingleFolder, MirrorStructure, ReplaceSource }
public enum ConflictPolicy { AddNumber, Overwrite, Skip }
public enum QueueOrder { AsAdded, ShortestFirst, SmallestFirst }
public enum ErrorPolicy { SkipAndContinue, RetryOnce, StopQueue }
public enum SourceAction { Keep, MoveToArchive, RecycleBin }
public enum PowerAction { None, Sleep, Shutdown }
public enum ProcessPriorityMode { Low, Normal }

/// <summary>Kuyruğun tamamı için geçerli dışa aktarma ve toplu işlem ayarları.</summary>
public sealed class BatchOptions
{
    public DestinationMode Destination { get; set; } = DestinationMode.BesideSource;
    public string OutputRoot { get; set; } = "";
    public string BesideSourceFolderName { get; set; } = Loc.T("Dönüştürülenler");
    public bool PresetSubfolder { get; set; }

    /// <summary>Etiketler: {ad} {önayar} {codec} {çözünürlük} {tarih} {sayaç} {sayaç:000}; İngilizce adları da tanınır ({name} {preset}…).</summary>
    public string NameTemplate { get; set; } = Loc.IsTurkish ? "{ad}_{önayar}" : "{name}_{preset}";
    public bool TransliterateTurkish { get; set; }
    public bool SpacesToUnderscore { get; set; }
    public ConflictPolicy Conflict { get; set; } = ConflictPolicy.AddNumber;

    public int GpuParallel { get; set; } = 2;
    public int CpuParallel { get; set; } = 1;
    public QueueOrder Order { get; set; } = QueueOrder.AsAdded;
    public ErrorPolicy OnError { get; set; } = ErrorPolicy.SkipAndContinue;
    public bool CheckDiskSpace { get; set; } = true;
    public ProcessPriorityMode Priority { get; set; } = ProcessPriorityMode.Low;

    public bool Verify { get; set; } = true;

    /// <summary>
    /// Arşiv küçültme: çıktı kaynaktan en az <see cref="MinSavingPercent"/> kadar küçük değilse silinir ve kaynak
    /// olduğu gibi bırakılır (iş "atlandı" sayılır). Yeniden kodlamak her zaman biraz kalite kaybettirir; karşılığında
    /// yer kazanılmıyorsa yapmaya değmez.
    /// </summary>
    public bool KeepOnlyIfSmaller { get; set; }
    /// <summary>Kodlamaya değmesi için gereken en az kazanç (yüzde).</summary>
    public int MinSavingPercent { get; set; } = 10;
    /// <summary>
    /// Kaynağın görüntüsü zaten hedef codec'le ya da daha verimlisiyle kodlanmışsa (HEVC kaynağı HEVC'ye, AV1 kaynağı
    /// HEVC'ye…) dosya atlanır. Aynı klasör ikinci kez tarandığında önceki çıktılar da böyle elenir.
    /// </summary>
    public bool SkipEfficientSources { get; set; }

    public SourceAction Source { get; set; } = SourceAction.Keep;
    public string ArchiveFolder { get; set; } = "";
    public bool PreserveFileDates { get; set; } = true;

    public bool Notify { get; set; } = true;
    public bool OpenOutputFolder { get; set; }
    public bool WriteReport { get; set; }
    public PowerAction Power { get; set; } = PowerAction.None;

    /// <summary>İşin kendi çıktı klasörü varsa ona göre uyarlanmış kopya; yoksa ayarların kendisi.</summary>
    public BatchOptions ForJob(ConversionJob job)
    {
        if (string.IsNullOrWhiteSpace(job.OutputFolder)) return this;
        var copy = (BatchOptions)MemberwiseClone();
        copy.Destination = DestinationMode.SingleFolder;
        copy.OutputRoot = job.OutputFolder;
        return copy;
    }
}

public sealed class WatchFolderRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Folder { get; set; } = "";
    public string PresetId { get; set; } = "";
    public bool IncludeSubfolders { get; set; } = true;
    public bool Enabled { get; set; } = true;
    /// <summary>Boşsa genel dışa aktarma ayarı kullanılır.</summary>
    public string OutputFolder { get; set; } = "";
}

/// <summary>Arayüz dili. "System": Windows Türkçe ise Türkçe, başka her dilde İngilizce.</summary>
public enum AppLanguage { System, Turkish, English }

/// <summary>Arayüzün renkleri: koyu, açık ya da Windows'un uygulama rengi ayarı neyse o.</summary>
public enum ThemeChoice { Dark, Light, System }

public sealed class AppSettings
{
    public string FFmpegPath { get; set; } = "";
    public string FFprobePath { get; set; } = "";
    public string DefaultPresetId { get; set; } = "youtube-4k-av1";
    public BatchOptions Batch { get; set; } = new();
    public List<WatchFolderRule> WatchFolders { get; set; } = [];
    public bool ExpertMode { get; set; }
    public ThemeChoice Theme { get; set; } = ThemeChoice.Dark;
    /// <summary>Arayüz dili; değişiklik uygulama yeniden açılınca geçerli olur.</summary>
    public AppLanguage Language { get; set; } = AppLanguage.System;
    /// <summary>Yeni sürüm arka planda indirilir ve uygulama bir sonraki açılışta kendini yeniler.</summary>
    public bool AutoUpdate { get; set; } = true;
    /// <summary>Kuyruktaki ayrıntı paneli açık mı? Kapalı başlar: kuyruk sayfanın bütün yüksekliğini kullanır.</summary>
    public bool QueueDetailsOpen { get; set; }
    /// <summary>Ayrıntı panelinin, kullanıcının üst kenarını sürükleyerek verdiği yükseklik.</summary>
    public double QueueDetailsHeight { get; set; } = 240;

    /// <summary>Bildirim alanında (sistem tepsisi) simge gösterilir; ilerleme ve bildirimler oradan izlenir.</summary>
    public bool TrayIcon { get; set; } = true;
    /// <summary>Pencere simge durumuna küçültülünce görev çubuğundan da kalkar, yalnızca tepside durur.</summary>
    public bool MinimizeToTray { get; set; }
    /// <summary>Dönüştürme sürerken pencere kapatılırsa uygulama kapanmaz; iş tepside sürer.</summary>
    public bool CloseToTray { get; set; }
}
