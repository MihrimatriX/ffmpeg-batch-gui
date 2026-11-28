using FFmpegBatchGui.Core.Models;

namespace FFmpegBatchGui.App.ViewModels;

public enum SettingKind { Segmented, Dropdown, Toggle, Number, Slider, Text }

/// <summary>
/// Bir ayarın tanımı: arayüz metni + EncodeSettings üzerindeki okuma/yazma.
/// "Tüm ayarlar" ekranı XAML'de tek tek yazılmaz; bu şemadan üretilir. Yeni ayar = buraya bir satır.
/// </summary>
public sealed class SettingDefinition
{
    public required string Section { get; init; }
    public required string Label { get; init; }
    public string Help { get; init; } = "";
    public string Flag { get; init; } = "";
    public bool Expert { get; init; }
    public string Keywords { get; init; } = "";
    public required SettingKind Kind { get; init; }
    public IReadOnlyList<OptionItem> Options { get; init; } = [];
    public required Func<EncodeSettings, object?> Get { get; init; }
    public required Action<EncodeSettings, object?> Set { get; init; }
    public double Min { get; init; }
    public double Max { get; init; } = 100;
    public string LowLabel { get; init; } = "";
    public string HighLabel { get; init; } = "";
    public string Unit { get; init; } = "";
    public string OnText { get; init; } = "Açık";
    public string OffText { get; init; } = "Kapalı";
    public string Placeholder { get; init; } = "";
    /// <summary>Bu ayar yalnızca koşul doğruysa gösterilir (ör. ProRes profili yalnızca ProRes'te).</summary>
    public Func<EncodeSettings, bool>? VisibleWhen { get; init; }
}

public sealed record SectionInfo(string Key, string Title, string Subtitle);

public static class SettingsSchema
{
    public static readonly IReadOnlyList<SectionInfo> Sections =
    [
        new("genel", "Genel", "Dosya türü ve hangi bölümün dönüştürüleceği"),
        new("video", "Video", "Sıkıştırma yöntemi ve kalite"),
        new("goruntu", "Görüntü", "Boyut, kare hızı, kırpma ve filtreler"),
        new("renk", "Renk ve HDR", "HDR koruma ve normal görüntüye çevirme"),
        new("ses", "Ses", "Codec, kalite, kanallar ve seviye eşitleme"),
        new("altyazi", "Altyazı", "Gömülü ve yanındaki altyazılar"),
        new("meta", "Meta veri ve bölümler", "Başlık, tarih, bölümler, web için hızlı başlatma"),
        new("ozel", "Özel argümanlar", "Arayüzde olmayan her FFmpeg seçeneği için"),
    ];

    private static OptionItem[] Enum<T>(params (T Value, string Label)[] items) where T : struct, System.Enum =>
        items.Select(i => new OptionItem(i.Label, i.Value)).ToArray();

    public static IReadOnlyList<SettingDefinition> Build() =>
    [
        // ---------------- Genel
        new()
        {
            Section = "genel", Label = "Dosya türü", Kind = SettingKind.Segmented,
            Help = "MP4 her yerde açılır; MKV her türlü ses ve altyazıyı taşır", Flag = "-f", Keywords = "container kapsayıcı format uzantı",
            Options = Enum((Container.Mp4, "MP4"), (Container.Mkv, "MKV"), (Container.WebM, "WebM"), (Container.Mov, "MOV"),
                           (Container.Mp3, "MP3"), (Container.M4a, "M4A"), (Container.Flac, "FLAC"), (Container.Opus, "Opus"), (Container.Wav, "WAV")),
            Get = s => s.Container, Set = (s, v) => s.Container = (Container)v!
        },
        new()
        {
            Section = "genel", Label = "Başlangıç", Kind = SettingKind.Number, Unit = "sn",
            Help = "Videonun bu saniyesinden başla (boş = baştan)", Flag = "-ss", Keywords = "trim kes başlangıç",
            Get = s => s.TrimStart, Set = (s, v) => s.TrimStart = v as double?
        },
        new()
        {
            Section = "genel", Label = "Bitiş", Kind = SettingKind.Number, Unit = "sn",
            Help = "Bu saniyede bitir (boş = sona kadar)", Flag = "-t", Keywords = "trim kes bitiş",
            Get = s => s.TrimEnd, Set = (s, v) => s.TrimEnd = v as double?
        },

        // ---------------- Video
        new()
        {
            Section = "video", Label = "Codec", Kind = SettingKind.Segmented,
            Help = "AV1 en küçük dosyayı verir, H.264 en eski cihazlarda bile açılır", Flag = "-c:v", Keywords = "codec video",
            Options = Enum((VideoCodec.H264, "H.264"), (VideoCodec.Hevc, "HEVC"), (VideoCodec.Av1, "AV1"), (VideoCodec.Vp9, "VP9"),
                           (VideoCodec.ProRes, "ProRes"), (VideoCodec.Ffv1, "FFV1"), (VideoCodec.Copy, "Kopyala"), (VideoCodec.None, "Video yok")),
            Get = s => s.Video.Codec, Set = (s, v) => s.Video.Codec = (VideoCodec)v!
        },
        new()
        {
            Section = "video", Label = "Kodlayıcı", Kind = SettingKind.Dropdown,
            Help = "Ekran kartı çok daha hızlıdır; işlemci aynı boyutta biraz daha iyi kalite verir", Flag = "nvenc / qsv / amf", Keywords = "encoder gpu cpu donanım nvenc qsv amf",
            Options = Enum((EncoderBackend.Auto, "Otomatik (önce ekran kartı)"), (EncoderBackend.Nvenc, "NVIDIA NVENC"), (EncoderBackend.Qsv, "Intel Quick Sync"),
                           (EncoderBackend.Amf, "AMD AMF"), (EncoderBackend.Cpu, "İşlemci (x264/x265/SVT-AV1)")),
            Get = s => s.Video.Backend, Set = (s, v) => s.Video.Backend = (EncoderBackend)v!,
            VisibleWhen = s => s.Video.Codec is VideoCodec.H264 or VideoCodec.Hevc or VideoCodec.Av1 or VideoCodec.Vp9
        },
        new()
        {
            Section = "video", Label = "Kalite kontrolü", Kind = SettingKind.Segmented,
            Help = "Sabit kalite çoğu durumda en iyi seçimdir; hedef boyut paylaşım sınırları içindir", Flag = "-crf / -cq / -b:v", Keywords = "rate control crf cq bitrate hedef boyut",
            Options = Enum((RateControl.ConstantQuality, "Sabit kalite"), (RateControl.AverageBitrate, "Ortalama bit hızı"), (RateControl.TargetSize, "Hedef boyut")),
            Get = s => s.Video.RateControl, Set = (s, v) => s.Video.RateControl = (RateControl)v!,
            VisibleWhen = IsEncodingLossy
        },
        new()
        {
            Section = "video", Label = "Kalite seviyesi", Kind = SettingKind.Slider, Min = 0, Max = 51,
            LowLabel = "Daha iyi görüntü", HighLabel = "Daha küçük dosya",
            Help = "Düşük sayı daha iyi görüntü ve daha büyük dosya demektir", Flag = "-crf / -cq", Keywords = "crf cq quality kalite",
            Get = s => (double)s.Video.Quality, Set = (s, v) => s.Video.Quality = (int)Math.Round((double)v!),
            VisibleWhen = s => IsEncodingLossy(s) && s.Video.RateControl == RateControl.ConstantQuality
        },
        new()
        {
            Section = "video", Label = "Video bit hızı", Kind = SettingKind.Number, Unit = "kbps",
            Help = "Saniyede kaç kilobit; 1080p için 6000–8000 iyi bir başlangıç", Flag = "-b:v", Keywords = "bitrate",
            Get = s => (double)s.Video.BitrateKbps, Set = (s, v) => s.Video.BitrateKbps = (int)((v as double?) ?? 6000),
            VisibleWhen = s => IsEncodingLossy(s) && s.Video.RateControl == RateControl.AverageBitrate
        },
        new()
        {
            Section = "video", Label = "Hedef boyut", Kind = SettingKind.Number, Unit = "MB",
            Help = "Çıktı bu boyutu geçmeyecek şekilde kalite otomatik ayarlanır", Flag = "-b:v (hesaplanır)", Keywords = "target size discord",
            Get = s => s.Video.TargetSizeMb, Set = (s, v) => s.Video.TargetSizeMb = (v as double?) ?? 10,
            VisibleWhen = s => IsEncodingLossy(s) && s.Video.RateControl == RateControl.TargetSize
        },
        new()
        {
            Section = "video", Label = "İki geçişli kodlama", Kind = SettingKind.Toggle,
            Help = "Hedef boyuta çok daha doğru oturur; süre iki katına çıkar (yalnızca işlemci kodlayıcılarında)", Flag = "-pass 1/2", Keywords = "2pass two pass",
            Get = s => s.Video.TwoPass, Set = (s, v) => s.Video.TwoPass = v is true,
            VisibleWhen = s => IsEncodingLossy(s) && s.Video.RateControl != RateControl.ConstantQuality
        },
        new()
        {
            Section = "video", Label = "Hız / verim", Kind = SettingKind.Segmented,
            Help = "Yavaş seçenek aynı kalitede daha küçük dosya üretir", Flag = "-preset", Keywords = "preset speed",
            Options = Enum((SpeedPreset.Fast, "Hızlı"), (SpeedPreset.Balanced, "Dengeli"), (SpeedPreset.Slow, "Yavaş")),
            Get = s => s.Video.Speed, Set = (s, v) => s.Video.Speed = (SpeedPreset)v!, VisibleWhen = IsEncodingLossy
        },
        new()
        {
            Section = "video", Label = "Renk derinliği", Kind = SettingKind.Segmented,
            Help = "10-bit gökyüzü ve gölgelerdeki bantlanmayı azaltır", Flag = "-pix_fmt", Keywords = "pix_fmt bit 10bit",
            Options = [new("8-bit", false), new("10-bit", true)],
            Get = s => s.Video.TenBit, Set = (s, v) => s.Video.TenBit = v is true, VisibleWhen = IsEncodingLossy
        },
        new()
        {
            Section = "video", Label = "ProRes profili", Kind = SettingKind.Segmented,
            Help = "HQ kurgu için standarttır; Proxy yavaş bilgisayarda akıcı kurgu sağlar", Flag = "-profile:v", Keywords = "prores",
            Options = Enum((ProResProfile.Proxy, "Proxy"), (ProResProfile.Lt, "LT"), (ProResProfile.Standard, "422"), (ProResProfile.Hq, "422 HQ"), (ProResProfile.FourFourFourFour, "4444")),
            Get = s => s.Video.ProResProfile, Set = (s, v) => s.Video.ProResProfile = (ProResProfile)v!,
            VisibleWhen = s => s.Video.Codec == VideoCodec.ProRes
        },
        new()
        {
            Section = "video", Label = "İnce ayar (tune)", Kind = SettingKind.Dropdown, Expert = true,
            Help = "İçerik türüne göre kodlayıcı davranışı", Flag = "-tune", Keywords = "tune film animation grain",
            Options = [new("Varsayılan", null), new("Film", "film"), new("Animasyon", "animation"), new("Kumlu görüntü", "grain"), new("Durağan görüntü", "stillimage"), new("Yüksek kalite (NVENC)", "hq"), new("Düşük gecikme", "ll")],
            Get = s => s.Video.Tune, Set = (s, v) => s.Video.Tune = v as string, VisibleWhen = IsEncodingLossy
        },
        new()
        {
            Section = "video", Label = "Profil", Kind = SettingKind.Dropdown, Expert = true,
            Help = "Eski televizyon ve telefonlarla uyum için", Flag = "-profile:v", Keywords = "profile level main high",
            Options = [new("Otomatik", null), new("baseline", "baseline"), new("main", "main"), new("high", "high"), new("main10", "main10")],
            Get = s => s.Video.Profile, Set = (s, v) => s.Video.Profile = v as string,
            VisibleWhen = s => s.Video.Codec is VideoCodec.H264 or VideoCodec.Hevc
        },
        new()
        {
            Section = "video", Label = "Anahtar kare aralığı", Kind = SettingKind.Number, Unit = "sn", Expert = true,
            Help = "İleri sarma hassasiyeti; YouTube 2 saniye önerir (boş = kodlayıcı varsayılanı)", Flag = "-g", Keywords = "keyint gop keyframe",
            Get = s => s.Video.KeyframeSeconds, Set = (s, v) => s.Video.KeyframeSeconds = v as double?, VisibleWhen = IsEncodingLossy
        },
        new()
        {
            Section = "video", Label = "B-kare sayısı", Kind = SettingKind.Number, Unit = "kare", Expert = true,
            Help = "Sıkıştırmayı artırır, oynatma yükünü biraz artırır (boş = varsayılan)", Flag = "-bf", Keywords = "bframes bf",
            Get = s => (double?)s.Video.BFrames, Set = (s, v) => s.Video.BFrames = v is double d ? (int)d : null, VisibleWhen = IsEncodingLossy
        },
        new()
        {
            Section = "video", Label = "İleriye bakma", Kind = SettingKind.Number, Unit = "kare", Expert = true,
            Help = "Kodlayıcının bit dağıtmadan önce kaç kareye baktığı", Flag = "-rc-lookahead", Keywords = "lookahead",
            Get = s => (double?)s.Video.Lookahead, Set = (s, v) => s.Video.Lookahead = v is double d ? (int)d : null, VisibleWhen = IsEncodingLossy
        },
        new()
        {
            Section = "video", Label = "Uyarlanabilir nicemleme", Kind = SettingKind.Toggle, Expert = true,
            Help = "Karanlık ve düz alanlarda kaliteyi korur (donanım kodlayıcılar)", Flag = "-spatial-aq 1", Keywords = "aq adaptive quantization",
            Get = s => s.Video.AdaptiveQuantization, Set = (s, v) => s.Video.AdaptiveQuantization = v is true, VisibleWhen = IsEncodingLossy
        },
        new()
        {
            Section = "video", Label = "Donanımla çözme", Kind = SettingKind.Toggle, Expert = true,
            Help = "Kaynağı da ekran kartında açar; CPU'yu rahatlatır", Flag = "-hwaccel cuda", Keywords = "hwaccel decode",
            Get = s => s.Video.HardwareDecode, Set = (s, v) => s.Video.HardwareDecode = v is true, VisibleWhen = IsEncodingLossy
        },

        // ---------------- Görüntü
        new()
        {
            Section = "goruntu", Label = "Çözünürlük", Kind = SettingKind.Segmented,
            Help = "En büyük yükseklik; oran her zaman korunur, küçük kaynak büyütülmez", Flag = "-vf scale", Keywords = "scale resolution boyut 1080 720 4k",
            Options = [new("Kaynak", null), new("2160p", 2160), new("1440p", 1440), new("1080p", 1080), new("720p", 720), new("480p", 480)],
            Get = s => s.Picture.MaxHeight, Set = (s, v) => s.Picture.MaxHeight = v as int?, VisibleWhen = IsReencodingVideo
        },
        new()
        {
            Section = "goruntu", Label = "Kare hızı", Kind = SettingKind.Segmented,
            Help = "En fazla bu kadar kare/sn; düşük kaynak artırılmaz", Flag = "fps=", Keywords = "fps framerate kare",
            Options = [new("Kaynak", null), new("60", 60.0), new("30", 30.0), new("25", 25.0), new("24", 24.0)],
            Get = s => s.Picture.MaxFps, Set = (s, v) => s.Picture.MaxFps = v as double?, VisibleWhen = IsReencodingVideo
        },
        new()
        {
            Section = "goruntu", Label = "Siyah bantları kırp", Kind = SettingKind.Toggle,
            Help = "Kenarlardaki siyah çubukları videonun 5 noktasından ölçüp kırpar", Flag = "cropdetect → crop", Keywords = "crop letterbox kırp",
            Get = s => s.Picture.AutoCrop, Set = (s, v) => s.Picture.AutoCrop = v is true, VisibleWhen = IsReencodingVideo
        },
        new()
        {
            Section = "goruntu", Label = "Döndür", Kind = SettingKind.Segmented,
            Help = "Telefonla yan çekilmiş videolar için", Flag = "transpose", Keywords = "rotate döndür",
            Options = [new("Yok", 0), new("90° sağa", 90), new("180°", 180), new("90° sola", 270)],
            Get = s => s.Picture.Rotate, Set = (s, v) => s.Picture.Rotate = (int)v!, VisibleWhen = IsReencodingVideo
        },
        new()
        {
            Section = "goruntu", Label = "Geçmeli görüntüyü düzelt", Kind = SettingKind.Segmented, Expert = true,
            Help = "Yalnızca eski TV ve kamera kayıtlarında gerekir", Flag = "bwdif", Keywords = "deinterlace yadif bwdif",
            Options = Enum((DeinterlaceMode.Off, "Kapalı"), (DeinterlaceMode.Auto, "Otomatik"), (DeinterlaceMode.Always, "Her zaman")),
            Get = s => s.Picture.Deinterlace, Set = (s, v) => s.Picture.Deinterlace = (DeinterlaceMode)v!, VisibleWhen = IsReencodingVideo
        },
        new()
        {
            Section = "goruntu", Label = "Gürültü azaltma", Kind = SettingKind.Segmented, Expert = true,
            Help = "Karanlık ya da eski çekimler için; işlemi yavaşlatır", Flag = "hqdn3d / nlmeans", Keywords = "denoise gürültü",
            Options = Enum((DenoiseLevel.Off, "Kapalı"), (DenoiseLevel.Light, "Hafif"), (DenoiseLevel.Medium, "Orta"), (DenoiseLevel.Strong, "Güçlü")),
            Get = s => s.Picture.Denoise, Set = (s, v) => s.Picture.Denoise = (DenoiseLevel)v!, VisibleWhen = IsReencodingVideo
        },
        new()
        {
            Section = "goruntu", Label = "Ölçekleme yöntemi", Kind = SettingKind.Dropdown, Expert = true,
            Help = "Küçültürken keskinliği belirler", Flag = "flags=", Keywords = "scaler lanczos bicubic",
            Options = [new("Lanczos (keskin)", "lanczos"), new("Bicubic", "bicubic"), new("Bilinear (hızlı)", "bilinear"), new("Spline", "spline")],
            Get = s => s.Picture.Scaler, Set = (s, v) => s.Picture.Scaler = v as string ?? "lanczos", VisibleWhen = IsReencodingVideo
        },

        // ---------------- Renk
        new()
        {
            Section = "renk", Label = "HDR’yi koru", Kind = SettingKind.Toggle,
            Help = "HDR kaynakta renk bilgisini çıktıya taşır (10-bit HEVC/AV1/VP9)", Flag = "-color_trc smpte2084", Keywords = "hdr pq hlg",
            Get = s => s.Color.KeepHdr, Set = (s, v) => s.Color.KeepHdr = v is true, VisibleWhen = IsReencodingVideo
        },
        new()
        {
            Section = "renk", Label = "HDR’yi normal görüntüye çevir", Kind = SettingKind.Toggle,
            Help = "HDR desteklemeyen ekranlarda soluk görünmeyi önler (yalnızca HDR kaynakta çalışır)", Flag = "zscale + tonemap", Keywords = "sdr tonemap hdr",
            Get = s => s.Color.ToneMapToSdr, Set = (s, v) => s.Color.ToneMapToSdr = v is true, VisibleWhen = IsReencodingVideo
        },
        new()
        {
            Section = "renk", Label = "Ton eşleme yöntemi", Kind = SettingKind.Segmented, Expert = true,
            Help = "Hable çoğu içerikte doğal görünür", Flag = "tonemap=", Keywords = "tonemap hable mobius reinhard",
            Options = [new("Hable", "hable"), new("Mobius", "mobius"), new("Reinhard", "reinhard"), new("Clip", "clip")],
            Get = s => s.Color.ToneMapAlgorithm, Set = (s, v) => s.Color.ToneMapAlgorithm = v as string ?? "hable",
            VisibleWhen = s => IsReencodingVideo(s) && s.Color.ToneMapToSdr
        },

        // ---------------- Ses
        new()
        {
            Section = "ses", Label = "Ses parçaları", Kind = SettingKind.Segmented,
            Help = "Hangi dillerin çıktıya gireceği", Flag = "-map 0:a", Keywords = "track dil language",
            Options = Enum((AudioTrackSelection.All, "Tümü"), (AudioTrackSelection.FirstOnly, "Yalnızca ilki")),
            Get = s => s.Audio.Tracks, Set = (s, v) => s.Audio.Tracks = (AudioTrackSelection)v!
        },
        new()
        {
            Section = "ses", Label = "Codec", Kind = SettingKind.Segmented,
            Help = "Opus en verimli, AAC en uyumlu, FLAC kayıpsız", Flag = "-c:a", Keywords = "audio codec aac opus flac mp3",
            Options = Enum((AudioCodec.Aac, "AAC"), (AudioCodec.Opus, "Opus"), (AudioCodec.Mp3, "MP3"), (AudioCodec.Flac, "FLAC"), (AudioCodec.Pcm, "PCM"), (AudioCodec.Copy, "Kopyala"), (AudioCodec.None, "Ses yok")),
            Get = s => s.Audio.Codec, Set = (s, v) => s.Audio.Codec = (AudioCodec)v!
        },
        new()
        {
            Section = "ses", Label = "Ses kalitesi", Kind = SettingKind.Segmented,
            Help = "Konuşma için 96, müzik için 192+ yeterlidir", Flag = "-b:a", Keywords = "bitrate kbps",
            Options = [new("64", 64), new("96", 96), new("128", 128), new("160", 160), new("192", 192), new("256", 256), new("320 kbps", 320)],
            Get = s => s.Audio.BitrateKbps, Set = (s, v) => s.Audio.BitrateKbps = (int)v!,
            VisibleWhen = s => s.Audio.Codec is AudioCodec.Aac or AudioCodec.Opus or AudioCodec.Mp3
        },
        new()
        {
            Section = "ses", Label = "Kanallar", Kind = SettingKind.Segmented,
            Help = "5.1 sesi telefonda dinlenecekse stereo'ya indirin", Flag = "-ac", Keywords = "stereo mono channels kanal",
            Options = [new("Kaynakla aynı", null), new("Stereo", 2), new("Mono", 1), new("5.1", 6)],
            Get = s => s.Audio.Channels, Set = (s, v) => s.Audio.Channels = v as int?,
            VisibleWhen = s => s.Audio.Codec is not (AudioCodec.Copy or AudioCodec.None)
        },
        new()
        {
            Section = "ses", Label = "Ses seviyesini eşitle", Kind = SettingKind.Toggle, OnText = "Açık",
            Help = "Videolar arası ses yüksekliği farkını giderir (EBU R128)", Flag = "loudnorm", Keywords = "loudnorm normalize lufs seviye",
            Get = s => s.Audio.Normalize, Set = (s, v) => s.Audio.Normalize = v is true,
            VisibleWhen = s => s.Audio.Codec is not (AudioCodec.Copy or AudioCodec.None)
        },
        new()
        {
            Section = "ses", Label = "Hedef ses yüksekliği", Kind = SettingKind.Segmented,
            Help = "YouTube/Spotify −14, podcast −16, yayın −23 LUFS", Flag = "I=", Keywords = "lufs loudnorm",
            Options = [new("−14 LUFS", -14.0), new("−16 LUFS", -16.0), new("−23 LUFS", -23.0)],
            Get = s => s.Audio.TargetLufs, Set = (s, v) => s.Audio.TargetLufs = (double)v!,
            VisibleWhen = s => s.Audio.Normalize
        },
        new()
        {
            Section = "ses", Label = "Önce ölç, sonra uygula", Kind = SettingKind.Toggle, Expert = true,
            Help = "İki geçişli eşitleme daha doğrudur; ölçüm biraz zaman alır", Flag = "loudnorm measured_I", Keywords = "loudnorm 2pass",
            Get = s => s.Audio.TwoPassNormalize, Set = (s, v) => s.Audio.TwoPassNormalize = v is true, VisibleWhen = s => s.Audio.Normalize
        },
        new()
        {
            Section = "ses", Label = "Örnekleme hızı", Kind = SettingKind.Segmented, Expert = true,
            Help = "Çoğu video 48 kHz kullanır", Flag = "-ar", Keywords = "sample rate khz",
            Options = [new("Kaynakla aynı", null), new("48 kHz", 48000), new("44,1 kHz", 44100)],
            Get = s => s.Audio.SampleRate, Set = (s, v) => s.Audio.SampleRate = v as int?,
            VisibleWhen = s => s.Audio.Codec is not (AudioCodec.Copy or AudioCodec.None)
        },

        // ---------------- Altyazı
        new()
        {
            Section = "altyazi", Label = "Altyazılar", Kind = SettingKind.Segmented,
            Help = "Videoya yakılan altyazı her oynatıcıda görünür ama kapatılamaz", Flag = "-c:s / subtitles=", Keywords = "subtitle burn hardsub",
            Options = Enum((SubtitleMode.Keep, "Koru"), (SubtitleMode.Drop, "Kaldır"), (SubtitleMode.BurnIn, "Videoya yak")),
            Get = s => s.Subtitles.Mode, Set = (s, v) => s.Subtitles.Mode = (SubtitleMode)v!
        },
        new()
        {
            Section = "altyazi", Label = "Yanındaki altyazı dosyasını ekle", Kind = SettingKind.Toggle,
            Help = "Aynı adlı .srt / .ass dosyası aranır", Flag = "-i dosya.srt", Keywords = "srt ass sidecar",
            Get = s => s.Subtitles.IncludeSidecar, Set = (s, v) => s.Subtitles.IncludeSidecar = v is true
        },

        // ---------------- Meta
        new()
        {
            Section = "meta", Label = "Meta veriyi koru", Kind = SettingKind.Toggle, Help = "Başlık, tarih, kamera bilgisi",
            Flag = "-map_metadata 0", Keywords = "metadata", Get = s => s.Metadata.KeepMetadata, Set = (s, v) => s.Metadata.KeepMetadata = v is true
        },
        new()
        {
            Section = "meta", Label = "Bölümleri koru", Kind = SettingKind.Toggle, Help = "Kaynakta bölüm işaretleri varsa",
            Flag = "-map_chapters 0", Keywords = "chapters bölüm", Get = s => s.Metadata.KeepChapters, Set = (s, v) => s.Metadata.KeepChapters = v is true
        },
        new()
        {
            Section = "meta", Label = "Web için hızlı başlat", Kind = SettingKind.Toggle, Help = "Video indirilirken oynamaya başlar (MP4/MOV)",
            Flag = "-movflags +faststart", Keywords = "faststart moov web", Get = s => s.Metadata.FastStart, Set = (s, v) => s.Metadata.FastStart = v is true
        },

        // ---------------- Özel
        new()
        {
            Section = "ozel", Label = "Girişten önce", Kind = SettingKind.Text, Expert = true, Placeholder = "-analyzeduration 100M",
            Help = "-i öncesine eklenir", Flag = "giriş seçenekleri", Keywords = "custom input",
            Get = s => s.Custom.InputArgs, Set = (s, v) => s.Custom.InputArgs = v as string ?? ""
        },
        new()
        {
            Section = "ozel", Label = "Ek video filtresi", Kind = SettingKind.Text, Expert = true, Placeholder = "eq=saturation=1.08",
            Help = "Filtre zincirinin sonuna eklenir", Flag = "-vf", Keywords = "filter vf custom",
            Get = s => s.Custom.ExtraVideoFilter, Set = (s, v) => s.Custom.ExtraVideoFilter = v as string ?? ""
        },
        new()
        {
            Section = "ozel", Label = "Çıkıştan önce", Kind = SettingKind.Text, Expert = true, Placeholder = "-metadata title=\"Kapadokya\"",
            Help = "Çıktı dosya adından hemen önce", Flag = "çıkış seçenekleri", Keywords = "custom output metadata",
            Get = s => s.Custom.OutputArgs, Set = (s, v) => s.Custom.OutputArgs = v as string ?? ""
        },
    ];

    private static bool IsReencodingVideo(EncodeSettings s) =>
        s.Video.Codec is not (VideoCodec.Copy or VideoCodec.None) && !EncodeSettings.IsAudioOnly(s.Container);

    private static bool IsEncodingLossy(EncodeSettings s) =>
        IsReencodingVideo(s) && s.Video.Codec is VideoCodec.H264 or VideoCodec.Hevc or VideoCodec.Av1 or VideoCodec.Vp9;
}
