using CommunityToolkit.Mvvm.ComponentModel;

namespace FFmpegBatchGui.Core.Models;

public enum JobStatus { Analyzing, Ready, Queued, Running, Paused, Completed, Failed, Canceled, Skipped }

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

    public Guid Id { get; } = Guid.NewGuid();
    public string SourcePath { get; }
    /// <summary>Dosya bir klasörle eklendiyse o klasör; "klasör yapısını koru" modunda kullanılır.</summary>
    public string? SourceRoot { get; }
    public string FileName => System.IO.Path.GetFileName(SourcePath);
    public DateTime AddedAt { get; } = DateTime.Now;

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
    [ObservableProperty] private string? _outputPath;
    [ObservableProperty] private long _outputSize;
    [ObservableProperty] private string? _encoderUsed;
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

    partial void OnStatusChanged(JobStatus value)
    {
        OnPropertyChanged(nameof(IsFinished));
        OnPropertyChanged(nameof(CanStart));
    }

    public void ResetForRun()
    {
        Progress = 0; Fps = 0; Speed = 0; Remaining = null; Error = null; SuggestedFix = null;
        OutputSize = 0; StartedAt = null; FinishedAt = null; Phase = null;
    }

    public void ApplyPreset(Preset preset)
    {
        Preset = preset;
        Settings = preset.Settings.Clone();
        IsCustomized = false;
    }
}
