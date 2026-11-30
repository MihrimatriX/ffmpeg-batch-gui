using FFmpegBatchGui.Core.Models;
using FFmpegBatchGui.Core.Presets;

namespace FFmpegBatchGui.Core.Queue;

/// <summary>Biten bir işin kalıcı kaydı. Kuyruktan silinse ve uygulama kapansa da Geçmiş ekranında kalır.</summary>
public sealed class HistoryEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string SourcePath { get; set; } = "";
    /// <summary>Birleştirilmiş işte bütün parçalar (ilki <see cref="SourcePath"/>); tek dosyada null.</summary>
    public List<string>? Parts { get; set; }
    public string? OutputPath { get; set; }
    public string PresetId { get; set; } = "";
    public string PresetName { get; set; } = "";
    public JobStatus Status { get; set; }
    public long SourceBytes { get; set; }
    public long OutputBytes { get; set; }
    public double MediaSeconds { get; set; }
    public double ElapsedSeconds { get; set; }
    public string? Encoder { get; set; }
    public string? Error { get; set; }
    public string Command { get; set; } = "";
    public string Log { get; set; } = "";
    public DateTime FinishedAt { get; set; }

    public static HistoryEntry From(ConversionJob job)
    {
        var lines = job.LogText.Split(Environment.NewLine);
        return new HistoryEntry
        {
            SourcePath = job.SourcePath,
            Parts = job.IsMerged ? job.Parts.ToList() : null,
            OutputPath = job.OutputPath,
            PresetId = job.Preset.Id,
            PresetName = job.IsCustomized ? job.Preset.Name + Loc.T(" · özel") : job.Preset.Name,
            Status = job.Status,
            SourceBytes = job.Media?.SizeBytes ?? 0,
            OutputBytes = job.OutputSize,
            MediaSeconds = job.Media?.Duration.TotalSeconds ?? 0,
            ElapsedSeconds = job.StartedAt is { } s && job.FinishedAt is { } f ? Math.Max(0, (f - s).TotalSeconds) : 0,
            Encoder = job.EncoderUsed,
            Error = job.Error,
            Command = job.Command,
            // Dosya şişmesin diye günlüğün yalnızca sonu saklanır
            Log = string.Join(Environment.NewLine, lines.Length > HistoryStore.MaxLogLines ? lines[^HistoryStore.MaxLogLines..] : lines),
            FinishedAt = job.FinishedAt ?? DateTime.Now
        };
    }
}

/// <summary>history.json: en yeni kayıt başta, en fazla <see cref="MaxEntries"/> kayıt.</summary>
public sealed class HistoryStore
{
    public const int MaxEntries = 300;
    public const int MaxLogLines = 60;
    private const string FileName = "history.json";

    private readonly JsonStore _store;
    private readonly List<HistoryEntry> _entries;
    private readonly object _lock = new();

    public event Action? Changed;

    public HistoryStore(JsonStore store)
    {
        _store = store;
        _entries = store.Load(FileName, () => new List<HistoryEntry>());
    }

    public IReadOnlyList<HistoryEntry> Entries
    {
        get { lock (_lock) return [.. _entries]; }
    }

    public HistoryEntry Add(ConversionJob job)
    {
        var entry = HistoryEntry.From(job);
        lock (_lock)
        {
            _entries.Insert(0, entry);
            if (_entries.Count > MaxEntries) _entries.RemoveRange(MaxEntries, _entries.Count - MaxEntries);
            Save();
        }
        Changed?.Invoke();
        return entry;
    }

    public void Remove(HistoryEntry entry)
    {
        lock (_lock)
        {
            if (!_entries.Remove(entry)) return;
            Save();
        }
        Changed?.Invoke();
    }

    public void Clear()
    {
        lock (_lock)
        {
            if (_entries.Count == 0) return;
            _entries.Clear();
            Save();
        }
        Changed?.Invoke();
    }

    private void Save()
    {
        // Geçmiş yazılamadı diye iş başarısız sayılmamalı (disk dolu, dosya kilitli)
        try { _store.Save(FileName, _entries); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
