using System.Text.Json;
using System.Text.Json.Serialization;

namespace FFmpegBatchGui.Core.Models;

// Yeni üyeler hep sona eklenir: ayarlar JSON'da adla saklansa da sıra, eski kayıtlarla uyum için değişmez.
public enum Container { Mp4, Mkv, WebM, Mov, Mp3, M4a, Flac, Opus, Wav, Gif }
public enum VideoCodec { H264, Hevc, Av1, Vp9, ProRes, Ffv1, Copy, None, DnxHr, Gif }
public enum EncoderBackend { Auto, Cpu, Nvenc, Qsv, Amf }
public enum RateControl { ConstantQuality, AverageBitrate, TargetSize, TargetQuality }
public enum SpeedPreset { Fast, Balanced, Slow }
public enum DeinterlaceMode { Off, Auto, Always }
public enum DenoiseLevel { Off, Light, Medium, Strong }
public enum AudioCodec { Aac, Opus, Flac, Mp3, Pcm, Copy, None, Ac3, Eac3, Alac, Vorbis }
public enum AudioTrackSelection { All, FirstOnly, ByLanguage }
public enum SubtitleMode { Keep, Drop, BurnIn }
public enum ProResProfile { Proxy = 0, Lt = 1, Standard = 2, Hq = 3, FourFourFourFour = 4 }
public enum DnxHrProfile { Lb, Sq, Hq, Hqx, FourFourFour }
public enum GifQuality { Best, Balanced, Small }
public enum WatermarkPosition { TopLeft, TopRight, BottomLeft, BottomRight, Center }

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

    /// <summary>Oynatma hızı çarpanı: 2 = iki kat hızlı, 0,5 = ağır çekim. Ses perdesi korunur.</summary>
    public double Speed { get; set; } = 1;
    /// <summary>Açılışta siyahtan / sessizlikten gelme süresi (saniye). 0 = yok.</summary>
    public double FadeIn { get; set; }
    /// <summary>Kapanışta siyaha / sessizliğe gitme süresi (saniye). 0 = yok.</summary>
    public double FadeOut { get; set; }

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
        Container.Gif => ".gif",
        _ => ".mp4"
    };

    public static bool IsAudioOnly(Container c) => c is Container.Mp3 or Container.M4a or Container.Flac or Container.Opus or Container.Wav;

    /// <summary>Hız çarpanı geçerli aralıkta mı ve 1'den farklı mı?</summary>
    [JsonIgnore] public bool ChangesSpeed => Speed is >= 0.25 and <= 4 && Math.Abs(Speed - 1) > 0.001;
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
    /// <summary>
    /// <see cref="RateControl.TargetQuality"/> için istenen VMAF puanı (0–100; 93 çoğu izleyici için kaynaktan ayırt edilemez).
    /// Kuyruk, kısa örnekleri deneyerek bu puanı tutturan en küçük dosyayı veren <see cref="Quality"/> değerini kendisi bulur.
    /// </summary>
    public double TargetVmaf { get; set; } = 93;
    public SpeedPreset Speed { get; set; } = SpeedPreset.Balanced;
    public bool TenBit { get; set; }
    public string? Tune { get; set; }
    public string? Profile { get; set; }
    public ProResProfile ProResProfile { get; set; } = ProResProfile.Hq;
    public DnxHrProfile DnxHrProfile { get; set; } = DnxHrProfile.Hq;
    public GifQuality GifQuality { get; set; } = GifQuality.Balanced;
    /// <summary>GIF sürekli tekrar etsin mi?</summary>
    public bool GifLoop { get; set; } = true;
    /// <summary>Anahtar kare aralığı (saniye). null = kodlayıcı varsayılanı.</summary>
    public double? KeyframeSeconds { get; set; }
    public int? BFrames { get; set; }
    public int? Lookahead { get; set; }
    public bool AdaptiveQuantization { get; set; } = true;
    /// <summary>Hedef boyut / ortalama bit hızında iki geçiş (yalnızca CPU kodlayıcılar).</summary>
    public bool TwoPass { get; set; } = true;
    public bool HardwareDecode { get; set; } = true;

    /// <summary>Kalite yerine bit hızı mı veriliyor? İki geçişli kodlama yalnızca bu durumda anlamlıdır.</summary>
    [JsonIgnore] public bool UsesBitrate => RateControl is RateControl.AverageBitrate or RateControl.TargetSize;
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
    public bool FlipHorizontal { get; set; }
    public bool FlipVertical { get; set; }

    /// <summary>Kenarlardan elle kırpma (piksel). Otomatik siyah bant kırpmasından sonra uygulanır.</summary>
    public int CropLeft { get; set; }
    public int CropRight { get; set; }
    public int CropTop { get; set; }
    public int CropBottom { get; set; }
    /// <summary>"9:16", "1:1" gibi hedef en-boy oranı; görüntü ortadan bu orana kırpılır. null = kırpma yok.</summary>
    public string? CropAspect { get; set; }

    public WatermarkSettings Watermark { get; set; } = new();
}

/// <summary>Videonun üstüne basılan logo / filigran resmi (PNG saydamlığı korunur).</summary>
public sealed class WatermarkSettings
{
    public string Path { get; set; } = "";
    public WatermarkPosition Position { get; set; } = WatermarkPosition.BottomRight;
    /// <summary>Logonun genişliği, video genişliğinin yüzdesi olarak.</summary>
    public double WidthPercent { get; set; } = 15;
    /// <summary>0–100. 100 = tam görünür.</summary>
    public double Opacity { get; set; } = 100;
    /// <summary>Kenardan uzaklık, video genişliğinin yüzdesi olarak.</summary>
    public double MarginPercent { get; set; } = 2;

    [JsonIgnore] public bool IsEnabled => !string.IsNullOrWhiteSpace(Path);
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
    /// <summary>"tr, en" gibi virgülle ayrılmış diller (Tracks = ByLanguage iken). İlk yazılan dil varsayılan parça olur.</summary>
    public string Languages { get; set; } = "";
    /// <summary>Ses düzeyi değişimi (dB). +6 ≈ iki kat yüksek, −6 ≈ yarısı. Seviye eşitleme açıkken kullanılmaz.</summary>
    public double GainDb { get; set; }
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
    /// <summary>"tr, en" gibi virgülle ayrılmış diller. Boş = tüm altyazılar.</summary>
    public string Languages { get; set; } = "";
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
        // Elle düzenlenmiş bir ayar dosyasından gelen NaN/Infinity kopyalamayı çökertmesin; normalleştirici düzeltir.
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        Converters = { new JsonStringEnumConverter() }
    };
}
