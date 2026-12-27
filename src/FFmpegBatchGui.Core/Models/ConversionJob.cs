using CommunityToolkit.Mvvm.ComponentModel;

namespace FFmpegBatchGui.Core.Models;

public enum JobStatus { Analyzing, Ready, Queued, Running, Paused, Completed, Failed, Canceled, Skipped }

/// <summary>Hata açıklamasının yanında sunulan, tek tıkla uygulanabilen düzeltme.</summary>
public enum FixAction { None, UseCpuEncoder, UseMkv, DownmixStereo, UseEightBit, DropSubtitles, ClearCustomArguments, OpenSettings }

/// <summary>
/// Kuyruktaki tek bir dosya. Özellikler arka plan iş parçacığından da güncellenir;
/// WPF, INotifyPropertyChanged bildirimlerini UI iş parçacığına kendisi taşır.
/// </summary>
public sealed partial class ConversionJob : ObservableObject
{
    public ConversionJob(string sourcePath, Preset preset, string? sourceRoot = null)
    {
        SourcePath = sourcePath;
        SourceRoot = sourceRoot;
        _preset = preset;
        _settings = preset.Settings.Clone();
    }

    /// <summary>Birden çok dosyayı sırayla tek çıktıda birleştiren iş. Çıktının adı ve yeri ilk dosyaya göre belirlenir.</summary>
    public ConversionJob(IReadOnlyList<string> parts, Preset preset) : this(parts[0], preset)
    {
        if (parts.Count > 1) Parts = parts.ToList();
    }

    public Guid Id { get; } = Guid.NewGuid();
    public string SourcePath { get; }
    /// <summary>Dosya bir klasörle eklendiyse o klasör; "klasör yapısını koru" modunda kullanılır.</summary>
    public string? SourceRoot { get; }
    /// <summary>Birleştirilecek dosyalar, eklenme sırasıyla (ilki <see cref="SourcePath"/>). Tek dosyalık işte boştur.</summary>
    public IReadOnlyList<string> Parts { get; } = [];
    public bool IsMerged => Parts.Count > 1;
    public string FileName => IsMerged
        ? Loc.T("{0} + {1} dosya", System.IO.Path.GetFileName(SourcePath), Parts.Count - 1)
        : System.IO.Path.GetFileName(SourcePath);
    public DateTime AddedAt { get; } = DateTime.Now;

    /// <summary>
    /// Listedeki sıra. Kuyruk motoru boşalan yere sıradaki işi seçerken bunu okur; arayüz, kullanıcı satırı
    /// taşıdığında günceller. Böylece sıra kuyruk çalışırken de değiştirilebilir.
    /// </summary>
    public double QueuePosition { get; set; }

    /// <summary>Listedeki 1'den başlayan sıra numarası; ad şablonundaki {sayaç} bunu kullanır.</summary>
    public int ListNumber => (int)Math.Clamp(QueuePosition, 0, int.MaxValue - 1) + 1;

    /// <summary>
    /// Doluysa çıktı, dışa aktarma düzeni ne olursa olsun bu klasöre yazılır (kendi çıktı klasörü olan izlenen klasör).
    /// </summary>
    public string? OutputFolder { get; init; }

    /// <summary>
    /// Kodlanan dosya yerine konamadıysa durduğu yer. Saatler süren kodlamanın sonucu silinmez, iş de kendiliğinden
    /// baştan denenmez.
    /// </summary>
    public string? KeptOutput { get; set; }

    /// <summary>
    /// Dosya aynı ayarlarla daha önce denenip yeterince küçülmemiş olsa da kodlanır: atlanan satırı kullanıcı kendisi
    /// yeniden başlattı.
    /// </summary>
    public bool IgnoreEarlierAttempt { get; set; }

    [ObservableProperty] private MediaInfo? _media;
    [ObservableProperty] private Preset _preset;
    [ObservableProperty] private EncodeSettings _settings;
    /// <summary>Kullanıcı bu dosyanın ayarlarını ön ayardan farklılaştırdı mı?</summary>
    [ObservableProperty] private bool _isCustomized;

    [ObservableProperty] private JobStatus _status = JobStatus.Analyzing;
    [ObservableProperty] private double _progress;
    [ObservableProperty] private double _fps;
    [ObservableProperty] private double _speed;
    [ObservableProperty] private TimeSpan? _remaining;
    [ObservableProperty] private string? _phase;
    [ObservableProperty] private string? _error;
    [ObservableProperty] private string? _suggestedFix;
    /// <summary>Önerilen düzeltme tek tıkla uygulanabiliyorsa ne yapılacağı.</summary>
    [ObservableProperty] private FixAction _fixAction;
    [ObservableProperty] private string? _outputPath;
    /// <summary>
    /// İş bitince kaynak kenara alındıysa yeni yeri (arşiv klasörü ya da ".orijinal" adı); yerindeyse null. Orijinalin
    /// yerine yazılan işte <see cref="SourcePath"/> artık çıktının kendisidir; eski video yalnızca buradan bulunur.
    /// </summary>
    [ObservableProperty] private string? _sourceMovedTo;
    /// <summary>İş bitince kaynak eski yerinden alındı mı (taşındı ya da geri dönüşüme gönderildi)?</summary>
    [ObservableProperty] private bool _sourceSetAside;
    [ObservableProperty] private long _outputSize;
    [ObservableProperty] private string? _encoderUsed;
    /// <summary>"Hedef kalite" aramasının bulduğu kalite değeri; arama yapılmadıysa null.</summary>
    [ObservableProperty] private int? _foundQuality;
    [ObservableProperty] private string? _thumbnailPath;
    [ObservableProperty] private DateTime? _startedAt;
    [ObservableProperty] private DateTime? _finishedAt;
    [ObservableProperty] private string _command = "";

    private readonly object _logLock = new();
    private readonly LinkedList<string> _log = new();
    private const int MaxLogLines = 2000;

    public void AppendLog(string line)
    {
        lock (_logLock)
        {
            _log.AddLast($"{DateTime.Now:HH:mm:ss} {line}");
            while (_log.Count > MaxLogLines) _log.RemoveFirst();
        }
        OnPropertyChanged(nameof(LogText));
    }

    public string LogText
    {
        get { lock (_logLock) return string.Join(Environment.NewLine, _log); }
    }

    public bool IsFinished => Status is JobStatus.Completed or JobStatus.Failed or JobStatus.Canceled or JobStatus.Skipped;
    public bool CanStart => Status is JobStatus.Ready or JobStatus.Failed or JobStatus.Canceled;
    public bool IsActive => Status is JobStatus.Queued or JobStatus.Running or JobStatus.Paused;

    partial void OnStatusChanged(JobStatus value)
    {
        OnPropertyChanged(nameof(IsFinished));
        OnPropertyChanged(nameof(CanStart));
        OnPropertyChanged(nameof(IsActive));
    }

    public void ResetForRun()
    {
        Progress = 0; Fps = 0; Speed = 0; Remaining = null; Error = null; SuggestedFix = null; FixAction = FixAction.None;
        OutputSize = 0; OutputPath = null; SourceMovedTo = null; SourceSetAside = false; FoundQuality = null; StartedAt = null; FinishedAt = null; Phase = null; Command = ""; KeptOutput = null;
    }

    /// <param name="keepTrim">Dosyaya özel kesim noktaları kalsın mı? (Toplu uygulamada kalır, "Ön ayara sıfırla"da silinir.)</param>
    public void ApplyPreset(Preset preset, bool keepTrim = false)
    {
        var settings = preset.Settings.Clone();
        var trimmed = keepTrim && KeepTrim(settings);
        Preset = preset;
        Settings = settings;
        IsCustomized = trimmed;
    }

    /// <summary>
    /// Başka bir dosyanın bütün kodlama ve çıktı ayarlarını alır. Ön ayar da gelir: çıktı adındaki etiket ondan
    /// okunur, yoksa aynı ayarla çıkan dosyalar farklı adlandırılırdı. Kesim noktaları dosyaya özeldir, değişmez;
    /// kopyalansaydı öteki videolar sessizce kısalırdı.
    /// </summary>
    public void CopySettingsFrom(ConversionJob other)
    {
        var settings = other.Settings.Clone();
        settings.TrimStart = settings.TrimEnd = null;
        KeepTrim(settings);
        Preset = other.Preset;
        Settings = settings;
        IsCustomized = other.IsCustomized || settings.TrimStart is not null || settings.TrimEnd is not null;
    }

    private bool KeepTrim(EncodeSettings target)
    {
        if (Settings.TrimStart is null && Settings.TrimEnd is null) return false;
        (target.TrimStart, target.TrimEnd) = (Settings.TrimStart, Settings.TrimEnd);
        return true;
    }
}
