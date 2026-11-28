using System.Text.Json;
using System.Text.Json.Serialization;

namespace FFmpegBatchGui.Core.Models;

public enum Container { Mp4, Mkv, WebM, Mov, Mp3, M4a, Flac, Opus, Wav }
public enum VideoCodec { H264, Hevc, Av1, Vp9, ProRes, Ffv1, Copy, None }
public enum EncoderBackend { Auto, Cpu, Nvenc, Qsv, Amf }
public enum RateControl { ConstantQuality, AverageBitrate, TargetSize }
public enum SpeedPreset { Fast, Balanced, Slow }
public enum DeinterlaceMode { Off, Auto, Always }
public enum DenoiseLevel { Off, Light, Medium, Strong }
public enum AudioCodec { Aac, Opus, Flac, Mp3, Pcm, Copy, None }
public enum AudioTrackSelection { All, FirstOnly }
public enum SubtitleMode { Keep, Drop, BurnIn }
public enum ProResProfile { Proxy = 0, Lt = 1, Standard = 2, Hq = 3, FourFourFourFour = 4 }

/// <summary>Bir dönüştürmenin tüm ayarları. Ön ayarlar bunun adlandırılmış kopyasıdır.</summary>
public sealed class EncodeSettings
{
    public Container Container { get; set; } = Container.Mp4;
    public VideoSettings Video { get; set; } = new();
    public PictureSettings Picture { get; set; } = new();
    public ColorSettings Color { get; set; } = new();
    public AudioSettings Audio { get; set; } = new();
    public SubtitleSettings Subtitles { get; set; } = new();
    public MetadataSettings Metadata { get; set; } = new();
    public CustomArguments Custom { get; set; } = new();

    /// <summary>Saniye cinsinden kırpma: yalnızca bir bölümü dönüştürmek için.</summary>
    public double? TrimStart { get; set; }
    public double? TrimEnd { get; set; }

    public EncodeSettings Clone() =>
        JsonSerializer.Deserialize<EncodeSettings>(JsonSerializer.Serialize(this, Json.Options), Json.Options)!;

    public static string ExtensionFor(Container c) => c switch
    {
        Container.Mp4 => ".mp4",
        Container.Mkv => ".mkv",
        Container.WebM => ".webm",
        Container.Mov => ".mov",
        Container.Mp3 => ".mp3",
        Container.M4a => ".m4a",
        Container.Flac => ".flac",
        Container.Opus => ".opus",
        Container.Wav => ".wav",
        _ => ".mp4"
    };

    public static bool IsAudioOnly(Container c) => c is Container.Mp3 or Container.M4a or Container.Flac or Container.Opus or Container.Wav;
}

public sealed class VideoSettings
{
    public VideoCodec Codec { get; set; } = VideoCodec.H264;
    public EncoderBackend Backend { get; set; } = EncoderBackend.Auto;
    public RateControl RateControl { get; set; } = RateControl.ConstantQuality;
    /// <summary>CRF / CQ / global_quality değeri. Düşük = daha iyi.</summary>
    public int Quality { get; set; } = 23;
    public int BitrateKbps { get; set; } = 6000;
    public double TargetSizeMb { get; set; } = 10;
    public SpeedPreset Speed { get; set; } = SpeedPreset.Balanced;
    public bool TenBit { get; set; }
    public string? Tune { get; set; }
    public string? Profile { get; set; }
    public ProResProfile ProResProfile { get; set; } = ProResProfile.Hq;
    /// <summary>Anahtar kare aralığı (saniye). null = kodlayıcı varsayılanı.</summary>
    public double? KeyframeSeconds { get; set; }
    public int? BFrames { get; set; }
    public int? Lookahead { get; set; }
    public bool AdaptiveQuantization { get; set; } = true;
    /// <summary>Hedef boyut / ortalama bit hızında iki geçiş (yalnızca CPU kodlayıcılar).</summary>
    public bool TwoPass { get; set; } = true;
    public bool HardwareDecode { get; set; } = true;
}

public sealed class PictureSettings
{
    /// <summary>En büyük yükseklik (720, 1080…). null = kaynakla aynı. Oran her zaman korunur.</summary>
    public int? MaxHeight { get; set; }
    public double? MaxFps { get; set; }
    public bool AutoCrop { get; set; }
    public DeinterlaceMode Deinterlace { get; set; } = DeinterlaceMode.Auto;
    public DenoiseLevel Denoise { get; set; } = DenoiseLevel.Off;
    public string Scaler { get; set; } = "lanczos";
    /// <summary>0, 90, 180, 270</summary>
    public int Rotate { get; set; }
}

public sealed class ColorSettings
{
    /// <summary>HDR kaynağı SDR'ye (BT.709) ton eşleyerek çevir.</summary>
    public bool ToneMapToSdr { get; set; }
    public string ToneMapAlgorithm { get; set; } = "hable";
    /// <summary>HDR renk bilgisini (BT.2020/PQ) çıktıya taşı.</summary>
    public bool KeepHdr { get; set; } = true;
}

public sealed class AudioSettings
{
    public AudioCodec Codec { get; set; } = AudioCodec.Aac;
    public int BitrateKbps { get; set; } = 160;
    /// <summary>null = kaynakla aynı</summary>
    public int? Channels { get; set; }
    public int? SampleRate { get; set; }
    public AudioTrackSelection Tracks { get; set; } = AudioTrackSelection.All;
    public bool Normalize { get; set; }
    public double TargetLufs { get; set; } = -14;
    public double TruePeak { get; set; } = -1.5;
    /// <summary>Önce ölç, sonra uygula (loudnorm iki geçiş). Daha doğru.</summary>
    public bool TwoPassNormalize { get; set; } = true;
}

public sealed class SubtitleSettings
{
    public SubtitleMode Mode { get; set; } = SubtitleMode.Keep;
    /// <summary>Kaynakla aynı adlı .srt/.ass dosyasını ekle.</summary>
    public bool IncludeSidecar { get; set; } = true;
}

public sealed class MetadataSettings
{
    public bool KeepMetadata { get; set; } = true;
    public bool KeepChapters { get; set; } = true;
    public bool FastStart { get; set; } = true;
}

public sealed class CustomArguments
{
    public string InputArgs { get; set; } = "";
    public string ExtraVideoFilter { get; set; } = "";
    public string OutputArgs { get; set; } = "";
}

public static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };
}
