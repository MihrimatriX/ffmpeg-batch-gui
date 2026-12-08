namespace FFmpegBatchGui.Core.Models;

public enum DestinationMode { BesideSource, SingleFolder, MirrorStructure }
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
    public int CpuParallel { get; set; } = DefaultCpuParallel(Environment.ProcessorCount);

    /// <summary>
    /// İlk açılışta (kayıtlı ayar yokken) işlemcide aynı anda kaç dosya dönüştürüleceği. Kullanıcı sonradan
    /// “Kayıt yeri” sayfasındaki − / + ile 1–8 arasında değiştirir; bu yalnızca başlangıç değeridir.
    /// </summary>
    /// <param name="logicalCores">Mantıksal çekirdek sayısı (Environment.ProcessorCount).</param>
    public static int DefaultCpuParallel(int logicalCores)
    {
        // TODO(human): çekirdek sayısına göre 1–8 arası bir başlangıç değeri döndürün.
        return 1;
    }
    public QueueOrder Order { get; set; } = QueueOrder.AsAdded;
    public ErrorPolicy OnError { get; set; } = ErrorPolicy.SkipAndContinue;
    public bool CheckDiskSpace { get; set; } = true;
    public ProcessPriorityMode Priority { get; set; } = ProcessPriorityMode.Low;

    public bool Verify { get; set; } = true;
    public SourceAction Source { get; set; } = SourceAction.Keep;
    public string ArchiveFolder { get; set; } = "";
    public bool PreserveFileDates { get; set; } = true;

    public bool Notify { get; set; } = true;
    public bool OpenOutputFolder { get; set; }
    public bool WriteReport { get; set; }
    public PowerAction Power { get; set; } = PowerAction.None;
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

    /// <summary>Bildirim alanında (sistem tepsisi) simge gösterilir; ilerleme ve bildirimler oradan izlenir.</summary>
    public bool TrayIcon { get; set; } = true;
    /// <summary>Pencere simge durumuna küçültülünce görev çubuğundan da kalkar, yalnızca tepside durur.</summary>
    public bool MinimizeToTray { get; set; }
    /// <summary>Dönüştürme sürerken pencere kapatılırsa uygulama kapanmaz; iş tepside sürer.</summary>
    public bool CloseToTray { get; set; }
}
