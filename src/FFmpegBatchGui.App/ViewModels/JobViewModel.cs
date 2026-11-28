using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using FFmpegBatchGui.App.Infrastructure;
using FFmpegBatchGui.App.Services;
using FFmpegBatchGui.Core.Models;
using FFmpegBatchGui.Core.Transcoding;

namespace FFmpegBatchGui.App.ViewModels;

/// <summary>Kuyruk satırı: <see cref="ConversionJob"/>'u insanın okuyacağı metinlere çevirir.</summary>
public sealed class JobViewModel : ObservableObject
{
    private readonly AppServices _services;

    public JobViewModel(ConversionJob job, AppServices services)
    {
        Job = job;
        _services = services;
        job.PropertyChanged += OnJobChanged;
    }

    public ConversionJob Job { get; }

    private void OnJobChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Günlük satırları çok sık gelir; yalnızca günlük metnini yenile
        if (e.PropertyName == nameof(ConversionJob.LogText)) { OnPropertyChanged(nameof(LogText)); return; }
        OnPropertyChanged(string.Empty);
    }

    public void Refresh() => OnPropertyChanged(string.Empty);

    public string FileName => Job.FileName;
    public string SourcePath => Job.SourcePath;
    public string? ThumbnailPath => Job.ThumbnailPath;
    public string LogText => Job.LogText;
    public string Command => Job.Command;

    /// <summary>Çalıştıysa gerçek komut, çalışmadıysa şimdiki ayarlarla oluşacak komut.</summary>
    public string CommandText
    {
        get
        {
            if (!string.IsNullOrEmpty(Job.Command)) return Job.Command;
            if (Job.Media is not { } m) return "Dosya analiz edilince komut burada görünür.";
            var s = SettingsNormalizer.Normalize(Job.Settings, m).Settings;
            var enc = s.Video.Codec == VideoCodec.None || !m.HasVideo ? null : _services.Encoders.Resolve(s.Video.Codec, s.Video.Backend);
            var args = ArgumentBuilder.Build(new BuildRequest
            {
                Media = m, Settings = s, Encoder = enc,
                OutputPath = System.IO.Path.GetFileNameWithoutExtension(Job.SourcePath) + EncodeSettings.ExtensionFor(s.Container)
            });
            return ArgSplitter.ToCommandLine("ffmpeg", args);
        }
    }
    public string PresetName => Job.IsCustomized ? Job.Preset.Name + " · özel" : Job.Preset.Name;

    public string DurationText => Job.Media is { } m ? Format.Duration(m.Duration) : "analiz ediliyor";
    public string SourceSizeText => Format.Bytes(Job.Media?.SizeBytes ?? new FileInfoSafe(Job.SourcePath).Length);
    public string FromText => Job.Media?.ShortDescription ?? "—";

    public string ToText
    {
        get
        {
            var s = SettingsNormalizer.Normalize(Job.Settings, Job.Media).Settings;
            var container = s.Container.ToString().ToUpperInvariant();
            if (s.Video.Codec == VideoCodec.None || Job.Media?.HasVideo == false)
                return $"{s.Audio.Codec.ToString().ToUpperInvariant()} ses";
            var codec = s.Video.Codec switch
            {
                VideoCodec.H264 => "H.264", VideoCodec.Hevc => "HEVC", VideoCodec.Av1 => "AV1", VideoCodec.Vp9 => "VP9",
                VideoCodec.ProRes => "ProRes", VideoCodec.Ffv1 => "FFV1", _ => "Kopya"
            };
            var bit = s.Video.TenBit && s.Video.Codec is VideoCodec.Hevc or VideoCodec.Av1 or VideoCodec.Vp9 ? " 10-bit" : "";
            var res = s.Picture.MaxHeight is int h && (Job.Media?.PrimaryVideo?.Height ?? 0) > h ? $" {h}p" : "";
            return $"{codec}{bit}{res} · {container}";
        }
    }

    public string StatusKind => Job.Status switch
    {
        JobStatus.Running => "run",
        JobStatus.Paused => "pause",
        JobStatus.Completed => "done",
        JobStatus.Failed => "err",
        JobStatus.Analyzing => "analyze",
        JobStatus.Skipped or JobStatus.Canceled => "skip",
        _ => "queued"
    };

    public string StatusLabel => Job.Status switch
    {
        JobStatus.Analyzing => "Analiz",
        JobStatus.Ready => "Hazır",
        JobStatus.Queued => "Sırada",
        JobStatus.Running => "Dönüştürülüyor",
        JobStatus.Paused => "Duraklatıldı",
        JobStatus.Completed => "Bitti",
        JobStatus.Failed => "Sorun var",
        JobStatus.Canceled => "İptal edildi",
        JobStatus.Skipped => "Atlandı",
        _ => ""
    };

    public double Progress => Job.Progress;
    public string PercentText => Job.Status is JobStatus.Ready or JobStatus.Queued or JobStatus.Analyzing ? "—" : $"{Job.Progress * 100:0}%";

    public string DetailText => Job.Status switch
    {
        JobStatus.Running when Job.Phase is { } p => p,
        JobStatus.Running => (Job.Remaining is { } r ? Format.Duration(r) + " kaldı" : "başlıyor") + (Job.Speed > 0 ? $" · {Format.Number(Job.Speed)}× hız" : ""),
        JobStatus.Paused => "duraklatıldı",
        JobStatus.Completed => CompletedDetail(),
        JobStatus.Failed => "durdu",
        JobStatus.Queued => "sırada",
        JobStatus.Analyzing => "ffprobe ile okunuyor",
        JobStatus.Skipped => Job.Error ?? "atlandı",
        JobStatus.Canceled => "iptal edildi",
        _ => "başlatılmayı bekliyor"
    };

    private string CompletedDetail()
    {
        var took = Job.StartedAt is { } s && Job.FinishedAt is { } f ? Format.Duration(f - s) + " sürdü" : "";
        var src = Job.Media?.SizeBytes ?? 0;
        if (src > 0 && Job.OutputSize > 0)
        {
            var change = (Job.OutputSize / (double)src - 1) * 100;
            return $"{took} · {Format.Bytes(Job.OutputSize)} ({(change <= 0 ? "−" : "+")}{Math.Abs(change):0}%)";
        }
        return took;
    }

    public bool HasError => Job.Status == JobStatus.Failed && Job.Error is not null;
    public string? ErrorText => Job.Error;
    public string? FixText => Job.SuggestedFix;

    public long EstimatedBytes => Job.Media is { } m
        ? Job.Status == JobStatus.Completed ? Job.OutputSize : TargetSizeCalculator.EstimateBytes(SettingsNormalizer.Normalize(Job.Settings, m).Settings, m)
        : 0;

    public string EstimatedText => Job.Status == JobStatus.Completed ? Format.Bytes(Job.OutputSize) + " (gerçek)" : EstimatedBytes > 0 ? "≈ " + Format.Bytes(EstimatedBytes) : "—";
    public double SizeRatio => Job.Media?.SizeBytes is > 0 and var src ? Math.Clamp(EstimatedBytes / (double)src, 0.02, 1) : 0;

    public string EncoderText
    {
        get
        {
            var s = SettingsNormalizer.Normalize(Job.Settings, Job.Media).Settings;
            if (s.Video.Codec == VideoCodec.None || Job.Media?.HasVideo == false) return "Yalnızca ses";
            return _services.Encoders.Resolve(s.Video.Codec, s.Video.Backend)?.DisplayName ?? "Uygun kodlayıcı yok";
        }
    }

    public bool IsHardware
    {
        get
        {
            var s = Job.Settings;
            return s.Video.Codec is not (VideoCodec.None or VideoCodec.Copy) && _services.Encoders.Resolve(s.Video.Codec, s.Video.Backend)?.IsHardware == true;
        }
    }

    /// <summary>Dosya henüz analiz edilmediyse boyutu doğrudan diskten oku.</summary>
    private readonly struct FileInfoSafe(string path)
    {
        public long Length { get { try { return new System.IO.FileInfo(path).Length; } catch { return 0; } } }
    }
}
