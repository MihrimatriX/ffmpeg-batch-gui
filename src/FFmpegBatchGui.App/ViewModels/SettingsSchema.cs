using FFmpegBatchGui.Core.Models;

namespace FFmpegBatchGui.App.ViewModels;

public enum SettingKind { Segmented, Dropdown, Toggle, Number, Slider, Text, File }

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
    public string OnText { get; init; } = Loc.T("Açık");
    public string OffText { get; init; } = Loc.T("Kapalı");
    public string Placeholder { get; init; } = "";
    /// <summary>Sayı alanı bir süredir: saniye yerine 1:30 ya da 1:02:03 biçiminde de yazılabilir.</summary>
    public bool IsTime { get; init; }
    /// <summary>Dosya seçme penceresinin süzgeci (yalnızca <see cref="SettingKind.File"/>).</summary>
    public string FileFilter { get; init; } = Loc.T("Tüm dosyalar|*.*");
    /// <summary>Bu ayar yalnızca koşul doğruysa gösterilir (ör. ProRes profili yalnızca ProRes'te).</summary>
    public Func<EncodeSettings, bool>? VisibleWhen { get; init; }
}

public sealed record SectionInfo(string Key, string Title, string Subtitle);

public static class SettingsSchema
{
    private static readonly Localized<SectionInfo[]> SectionTable = new(() =>
    [
        new("genel", Loc.T("Genel"), Loc.T("Dosya türü, hangi bölümün dönüştürüleceği, hız ve karartma")),
        new("video", "Video", Loc.T("Sıkıştırma yöntemi ve kalite")),
        new("goruntu", Loc.T("Görüntü"), Loc.T("Boyut, kare hızı, kırpma ve filtreler")),
        new("filigran", Loc.T("Filigran"), Loc.T("Videonun üstüne logo ya da kanal işareti")),
        new("renk", Loc.T("Renk ve HDR"), Loc.T("HDR koruma ve normal görüntüye çevirme")),
        new("ses", Loc.T("Ses"), Loc.T("Parça seçimi, codec, kalite, kanallar ve ses düzeyi")),
        new("altyazi", Loc.T("Altyazı"), Loc.T("Gömülü ve yanındaki altyazılar, dil seçimi")),
        new("meta", Loc.T("Meta veri ve bölümler"), Loc.T("Başlık, tarih, bölümler, web için hızlı başlatma")),
        new("ozel", Loc.T("Özel argümanlar"), Loc.T("Arayüzde olmayan her FFmpeg seçeneği için")),
    ]);

    public static IReadOnlyList<SectionInfo> Sections => SectionTable.Value;

    private static OptionItem[] Enum<T>(params (T Value, string Label)[] items) where T : struct, System.Enum =>
        items.Select(i => new OptionItem(i.Label, i.Value)).ToArray();

    public static IReadOnlyList<SettingDefinition> Build() =>
    [
        // ---------------- Genel
        new()
        {
            Section = "genel", Label = Loc.T("Dosya türü"), Kind = SettingKind.Segmented,
            Help = Loc.T("MP4 her yerde açılır; MKV her türlü ses ve altyazıyı taşır; GIF sessiz, kısa döngüler içindir"), Flag = "-f", Keywords = "container kapsayıcı format uzantı gif",
            Options = Enum((Container.Mp4, "MP4"), (Container.Mkv, "MKV"), (Container.WebM, "WebM"), (Container.Mov, "MOV"), (Container.Gif, "GIF"),
                           (Container.Mp3, "MP3"), (Container.M4a, "M4A"), (Container.Flac, "FLAC"), (Container.Opus, "Opus"), (Container.Wav, "WAV")),
            Get = s => s.Container, Set = (s, v) => s.Container = (Container)v!
        },
        new()
        {
            Section = "genel", Label = Loc.T("Başlangıç"), Kind = SettingKind.Number, IsTime = true, Unit = Loc.T("sn ya da dk:sn"), Placeholder = "1:23:45",
            Help = Loc.T("Videonun bu saniyesinden başla (boş = baştan)"), Flag = "-ss", Keywords = "trim kes başlangıç",
            Get = s => s.TrimStart, Set = (s, v) => s.TrimStart = v as double?
        },
        new()
        {
            Section = "genel", Label = Loc.T("Bitiş"), Kind = SettingKind.Number, IsTime = true, Unit = Loc.T("sn ya da dk:sn"), Placeholder = "1:23:45",
            Help = Loc.T("Bu saniyede bitir (boş = sona kadar)"), Flag = "-t", Keywords = "trim kes bitiş",
            Get = s => s.TrimEnd, Set = (s, v) => s.TrimEnd = v as double?
        },
        new()
        {
            Section = "genel", Label = Loc.T("Hız"), Kind = SettingKind.Segmented,
            Help = Loc.T("Hızlandırılmış çekim ya da ağır çekim; sesin perdesi korunur"), Flag = "setpts + atempo", Keywords = "speed hız ağır çekim slow motion timelapse hızlandır",
            Options = [new("0,25×", 0.25), new("0,5×", 0.5), new("Normal", 1.0), new("1,5×", 1.5), new("2×", 2.0), new("4×", 4.0)],
            Get = s => s.Speed, Set = (s, v) => s.Speed = v is double d ? d : 1,
            VisibleWhen = s => s.Video.Codec != VideoCodec.Copy && s.Audio.Codec != AudioCodec.Copy
        },
        new()
        {
            Section = "genel", Label = Loc.T("Açılışta karart"), Kind = SettingKind.Number, Unit = Loc.T("sn"),
            Help = Loc.T("Görüntü siyahtan, ses sessizlikten bu sürede gelir (boş = yok)"), Flag = "fade / afade t=in", Keywords = "fade in karart açılış geçiş",
            Get = s => s.FadeIn > 0 ? s.FadeIn : null, Set = (s, v) => s.FadeIn = (v as double?) ?? 0
        },
        new()
        {
            Section = "genel", Label = Loc.T("Kapanışta karart"), Kind = SettingKind.Number, Unit = Loc.T("sn"),
            Help = Loc.T("Sonda görüntü siyaha, ses sessizliğe bu sürede gider (boş = yok)"), Flag = "fade / afade t=out", Keywords = "fade out karart kapanış geçiş",
            Get = s => s.FadeOut > 0 ? s.FadeOut : null, Set = (s, v) => s.FadeOut = (v as double?) ?? 0
        },

        // ---------------- Video
        new()
        {
            Section = "video", Label = "Codec", Kind = SettingKind.Segmented,
            Help = Loc.T("AV1 en küçük dosyayı verir, H.264 en eski cihazlarda bile açılır"), Flag = "-c:v", Keywords = "codec video",
            Options = Enum((VideoCodec.H264, "H.264"), (VideoCodec.Hevc, "HEVC"), (VideoCodec.Av1, "AV1"), (VideoCodec.Vp9, "VP9"),
                           (VideoCodec.ProRes, "ProRes"), (VideoCodec.DnxHr, "DNxHR"), (VideoCodec.Ffv1, "FFV1"), (VideoCodec.Copy, Loc.T("Kopyala")), (VideoCodec.None, Loc.T("Video yok"))),
            Get = s => s.Video.Codec, Set = (s, v) => s.Video.Codec = (VideoCodec)v!,
            VisibleWhen = s => !IsGif(s) && !EncodeSettings.IsAudioOnly(s.Container)
        },
        new()
        {
            Section = "video", Label = Loc.T("GIF kalitesi"), Kind = SettingKind.Segmented,
            Help = Loc.T("Renk paleti videonun kendisinden üretilir; “Küçük dosya” 64 renk kullanır"), Flag = "palettegen + paletteuse", Keywords = "gif palette dither renk",
            Options = Enum((GifQuality.Best, Loc.T("En iyi")), (GifQuality.Balanced, Loc.T("Dengeli")), (GifQuality.Small, Loc.T("Küçük dosya"))),
            Get = s => s.Video.GifQuality, Set = (s, v) => s.Video.GifQuality = (GifQuality)v!, VisibleWhen = IsGif
        },
        new()
        {
            Section = "video", Label = Loc.T("GIF döngüsü"), Kind = SettingKind.Toggle, OnText = Loc.T("Sürekli tekrar eder"), OffText = Loc.T("Bir kez oynar"),
            Help = Loc.T("Çoğu sohbet ve web sitesi sürekli dönen GIF bekler"), Flag = "-loop 0", Keywords = "gif loop döngü tekrar",
            Get = s => s.Video.GifLoop, Set = (s, v) => s.Video.GifLoop = v is true, VisibleWhen = IsGif
        },
        new()
        {
            Section = "video", Label = Loc.T("Kodlayıcı"), Kind = SettingKind.Dropdown,
            Help = Loc.T("Ekran kartı çok daha hızlıdır; işlemci aynı boyutta biraz daha iyi kalite verir"), Flag = "nvenc / qsv / amf", Keywords = "encoder gpu cpu donanım nvenc qsv amf",
            Options = Enum((EncoderBackend.Auto, Loc.T("Otomatik (önce ekran kartı)")), (EncoderBackend.Nvenc, "NVIDIA NVENC"), (EncoderBackend.Qsv, "Intel Quick Sync"),
                           (EncoderBackend.Amf, "AMD AMF"), (EncoderBackend.Cpu, Loc.T("İşlemci (x264/x265/SVT-AV1)"))),
            Get = s => s.Video.Backend, Set = (s, v) => s.Video.Backend = (EncoderBackend)v!,
            VisibleWhen = IsEncodingLossy
        },
        new()
        {
            Section = "video", Label = Loc.T("Kalite kontrolü"), Kind = SettingKind.Segmented,
            Help = Loc.T("Sabit kalite çoğu durumda en iyi seçimdir; hedef kalite doğru değeri her video için ölçerek bulur; hedef boyut paylaşım sınırları içindir"),
            Flag = "-crf / -cq / -b:v", Keywords = "rate control crf cq bitrate hedef boyut hedef kalite vmaf",
            Options = Enum((RateControl.ConstantQuality, Loc.T("Sabit kalite")), (RateControl.TargetQuality, Loc.T("Hedef kalite")),
                           (RateControl.AverageBitrate, Loc.T("Ortalama bit hızı")), (RateControl.TargetSize, Loc.T("Hedef boyut"))),
            Get = s => s.Video.RateControl, Set = (s, v) => s.Video.RateControl = (RateControl)v!,
            VisibleWhen = IsEncodingLossy
        },
        new()
        {
            Section = "video", Label = Loc.T("Kalite seviyesi"), Kind = SettingKind.Slider, Min = 0, Max = 51,
            LowLabel = Loc.T("Daha iyi görüntü"), HighLabel = Loc.T("Daha küçük dosya"),
            Help = Loc.T("Düşük sayı daha iyi görüntü ve daha büyük dosya demektir"), Flag = "-crf / -cq", Keywords = "crf cq quality kalite",
            Get = s => (double)s.Video.Quality, Set = (s, v) => s.Video.Quality = (int)Math.Round((double)v!),
            VisibleWhen = s => IsEncodingLossy(s) && s.Video.RateControl == RateControl.ConstantQuality
        },
        new()
        {
            Section = "video", Label = Loc.T("Hedef VMAF"), Kind = SettingKind.Slider, Min = 80, Max = 99,
            LowLabel = Loc.T("Daha küçük dosya"), HighLabel = Loc.T("Kaynağa daha yakın"),
            Help = Loc.T("Videodan kısa örnekler denenir ve bu puanı tutturan en küçük dosya ayarı bulunur. 93 çoğu izleyici için kaynaktan ayırt edilemez; 95 ve üstü arşiv içindir. Kodlamadan önce birkaç dakika ölçüm yapılır"),
            Flag = "libvmaf", Keywords = "vmaf hedef kalite target quality crf arama ab-av1 ölçüm",
            Get = s => s.Video.TargetVmaf, Set = (s, v) => s.Video.TargetVmaf = Math.Round((double)v!),
            VisibleWhen = s => IsEncodingLossy(s) && s.Video.RateControl == RateControl.TargetQuality
        },
        new()
        {
            Section = "video", Label = Loc.T("Video bit hızı"), Kind = SettingKind.Number, Unit = "kbps",
            Help = Loc.T("Saniyede kaç kilobit; 1080p için 6000–8000 iyi bir başlangıç"), Flag = "-b:v", Keywords = "bitrate",
            Get = s => (double)s.Video.BitrateKbps, Set = (s, v) => s.Video.BitrateKbps = (int)((v as double?) ?? 6000),
            VisibleWhen = s => IsEncodingLossy(s) && s.Video.RateControl == RateControl.AverageBitrate
        },
        new()
        {
            Section = "video", Label = Loc.T("Hedef boyut"), Kind = SettingKind.Number, Unit = "MB",
            Help = Loc.T("Çıktı bu boyutu geçmeyecek şekilde kalite otomatik ayarlanır"), Flag = Loc.T("-b:v (hesaplanır)"), Keywords = "target size discord",
            Get = s => s.Video.TargetSizeMb, Set = (s, v) => s.Video.TargetSizeMb = (v as double?) ?? 10,
            VisibleWhen = s => IsEncodingLossy(s) && s.Video.RateControl == RateControl.TargetSize
        },
        new()
        {
            Section = "video", Label = Loc.T("İki geçişli kodlama"), Kind = SettingKind.Toggle,
            Help = Loc.T("Hedef boyuta çok daha doğru oturur; süre iki katına çıkar (yalnızca işlemci kodlayıcılarında)"), Flag = "-pass 1/2", Keywords = "2pass two pass",
            Get = s => s.Video.TwoPass, Set = (s, v) => s.Video.TwoPass = v is true,
            VisibleWhen = s => IsEncodingLossy(s) && s.Video.UsesBitrate
        },
        new()
        {
            Section = "video", Label = Loc.T("Hız / verim"), Kind = SettingKind.Segmented,
            Help = Loc.T("Yavaş seçenek aynı kalitede daha küçük dosya üretir"), Flag = "-preset", Keywords = "preset speed",
            Options = Enum((SpeedPreset.Fast, Loc.T("Hızlı")), (SpeedPreset.Balanced, Loc.T("Dengeli")), (SpeedPreset.Slow, Loc.T("Yavaş"))),
            Get = s => s.Video.Speed, Set = (s, v) => s.Video.Speed = (SpeedPreset)v!, VisibleWhen = IsEncodingLossy
        },
        new()
        {
            Section = "video", Label = Loc.T("Renk derinliği"), Kind = SettingKind.Segmented,
            Help = Loc.T("10-bit gökyüzü ve gölgelerdeki bantlanmayı azaltır"), Flag = "-pix_fmt", Keywords = "pix_fmt bit 10bit",
            Options = [new("8-bit", false), new("10-bit", true)],
            Get = s => s.Video.TenBit, Set = (s, v) => s.Video.TenBit = v is true, VisibleWhen = IsEncodingLossy
        },
        new()
        {
            Section = "video", Label = Loc.T("ProRes profili"), Kind = SettingKind.Segmented,
            Help = Loc.T("HQ kurgu için standarttır; Proxy yavaş bilgisayarda akıcı kurgu sağlar"), Flag = "-profile:v", Keywords = "prores",
            Options = Enum((ProResProfile.Proxy, "Proxy"), (ProResProfile.Lt, "LT"), (ProResProfile.Standard, "422"), (ProResProfile.Hq, "422 HQ"), (ProResProfile.FourFourFourFour, "4444")),
            Get = s => s.Video.ProResProfile, Set = (s, v) => s.Video.ProResProfile = (ProResProfile)v!,
            VisibleWhen = s => s.Video.Codec == VideoCodec.ProRes && IsReencodingVideo(s) && !IsGif(s)
        },
        new()
        {
            Section = "video", Label = Loc.T("DNxHR profili"), Kind = SettingKind.Segmented,
            Help = Loc.T("DaVinci Resolve ve Avid için kurgu formatı. HQ 8-bit, HQX 10-bit; LB yavaş bilgisayarda proxy içindir"), Flag = "-profile:v dnxhr_hq", Keywords = "dnxhr dnxhd avid resolve kurgu",
            Options = Enum((DnxHrProfile.Lb, "LB"), (DnxHrProfile.Sq, "SQ"), (DnxHrProfile.Hq, "HQ"), (DnxHrProfile.Hqx, "HQX 10-bit"), (DnxHrProfile.FourFourFour, "444")),
            Get = s => s.Video.DnxHrProfile, Set = (s, v) => s.Video.DnxHrProfile = (DnxHrProfile)v!,
            VisibleWhen = s => s.Video.Codec == VideoCodec.DnxHr && IsReencodingVideo(s) && !IsGif(s)
        },
        new()
        {
            Section = "video", Label = Loc.T("İnce ayar (tune)"), Kind = SettingKind.Dropdown, Expert = true,
            Help = Loc.T("İçerik türüne göre kodlayıcı davranışı"), Flag = "-tune", Keywords = "tune film animation grain",
            Options = [new(Loc.T("Varsayılan"), null), new("Film", "film"), new(Loc.T("Animasyon"), "animation"), new(Loc.T("Kumlu görüntü"), "grain"), new(Loc.T("Durağan görüntü"), "stillimage"), new(Loc.T("Yüksek kalite (NVENC)"), "hq"), new(Loc.T("Düşük gecikme"), "ll")],
            Get = s => s.Video.Tune, Set = (s, v) => s.Video.Tune = v as string, VisibleWhen = IsEncodingLossy
        },
        new()
        {
            Section = "video", Label = Loc.T("Profil"), Kind = SettingKind.Dropdown, Expert = true,
            Help = Loc.T("Eski televizyon ve telefonlarla uyum için"), Flag = "-profile:v", Keywords = "profile level main high",
            Options = [new(Loc.T("Otomatik"), null), new("baseline", "baseline"), new("main", "main"), new("high", "high"), new("main10", "main10")],
            Get = s => s.Video.Profile, Set = (s, v) => s.Video.Profile = v as string,
            VisibleWhen = s => IsEncodingLossy(s) && s.Video.Codec is VideoCodec.H264 or VideoCodec.Hevc
        },
        new()
        {
            Section = "video", Label = Loc.T("Anahtar kare aralığı"), Kind = SettingKind.Number, Unit = Loc.T("sn"), Expert = true,
            Help = Loc.T("İleri sarma hassasiyeti; YouTube 2 saniye önerir (boş = kodlayıcı varsayılanı)"), Flag = "-g", Keywords = "keyint gop keyframe",
            Get = s => s.Video.KeyframeSeconds, Set = (s, v) => s.Video.KeyframeSeconds = v as double?, VisibleWhen = IsEncodingLossy
        },
        new()
        {
            Section = "video", Label = Loc.T("B-kare sayısı"), Kind = SettingKind.Number, Unit = Loc.T("kare"), Expert = true,
            Help = Loc.T("Sıkıştırmayı artırır, oynatma yükünü biraz artırır (boş = varsayılan)"), Flag = "-bf", Keywords = "bframes bf",
            Get = s => (double?)s.Video.BFrames, Set = (s, v) => s.Video.BFrames = v is double d ? (int)d : null, VisibleWhen = IsEncodingLossy
        },
        new()
        {
            Section = "video", Label = Loc.T("İleriye bakma"), Kind = SettingKind.Number, Unit = Loc.T("kare"), Expert = true,
            Help = Loc.T("Kodlayıcının bit dağıtmadan önce kaç kareye baktığı"), Flag = "-rc-lookahead", Keywords = "lookahead",
            Get = s => (double?)s.Video.Lookahead, Set = (s, v) => s.Video.Lookahead = v is double d ? (int)d : null, VisibleWhen = IsEncodingLossy
        },
        new()
        {
            Section = "video", Label = Loc.T("Uyarlanabilir nicemleme"), Kind = SettingKind.Toggle, Expert = true,
            Help = Loc.T("Karanlık ve düz alanlarda kaliteyi korur (donanım kodlayıcılar)"), Flag = "-spatial-aq 1", Keywords = "aq adaptive quantization",
            Get = s => s.Video.AdaptiveQuantization, Set = (s, v) => s.Video.AdaptiveQuantization = v is true, VisibleWhen = IsEncodingLossy
        },
        new()
        {
            Section = "video", Label = Loc.T("Donanımla çözme"), Kind = SettingKind.Toggle, Expert = true,
            Help = Loc.T("Kaynağı da ekran kartında açar; CPU'yu rahatlatır"), Flag = "-hwaccel cuda", Keywords = "hwaccel decode",
            Get = s => s.Video.HardwareDecode, Set = (s, v) => s.Video.HardwareDecode = v is true, VisibleWhen = IsEncodingLossy
        },

        // ---------------- Görüntü
        new()
        {
            Section = "goruntu", Label = Loc.T("Çözünürlük"), Kind = SettingKind.Segmented,
            Help = Loc.T("En büyük yükseklik; oran her zaman korunur, küçük kaynak büyütülmez"), Flag = "-vf scale", Keywords = "scale resolution boyut 1080 720 4k",
            Options = [new(Loc.T("Kaynak"), null), new("2160p", 2160), new("1440p", 1440), new("1080p", 1080), new("720p", 720), new("480p", 480)],
            Get = s => s.Picture.MaxHeight, Set = (s, v) => s.Picture.MaxHeight = v as int?, VisibleWhen = IsReencodingVideo
        },
        new()
        {
            Section = "goruntu", Label = Loc.T("Kare hızı"), Kind = SettingKind.Segmented,
            Help = Loc.T("En fazla bu kadar kare/sn; düşük kaynak artırılmaz"), Flag = "fps=", Keywords = "fps framerate kare",
            Options = [new(Loc.T("Kaynak"), null), new("60", 60.0), new("30", 30.0), new("25", 25.0), new("24", 24.0), new("15", 15.0), new("10", 10.0)],
            Get = s => s.Picture.MaxFps, Set = (s, v) => s.Picture.MaxFps = v as double?, VisibleWhen = IsReencodingVideo
        },
        new()
        {
            Section = "goruntu", Label = Loc.T("Siyah bantları kırp"), Kind = SettingKind.Toggle,
            Help = Loc.T("Kenarlardaki siyah çubukları videonun 5 noktasından ölçüp kırpar"), Flag = "cropdetect → crop", Keywords = "crop letterbox kırp",
            Get = s => s.Picture.AutoCrop, Set = (s, v) => s.Picture.AutoCrop = v is true, VisibleWhen = IsReencodingVideo
        },
        new()
        {
            Section = "goruntu", Label = Loc.T("Orana göre kırp"), Kind = SettingKind.Segmented,
            Help = Loc.T("Görüntüyü ortadan bu en-boy oranına kırpar; yatay videoyu dikey paylaşım için 9:16 yapın"), Flag = "crop", Keywords = "crop aspect oran 9:16 dikey kare reels shorts tiktok",
            Options = [new(Loc.T("Kırpma"), null), new("16:9", "16:9"), new("9:16", "9:16"), new("1:1", "1:1"), new("4:5", "4:5"), new("4:3", "4:3"), new("21:9", "21:9")],
            Get = s => s.Picture.CropAspect, Set = (s, v) => s.Picture.CropAspect = v as string, VisibleWhen = IsReencodingVideo
        },
        new()
        {
            Section = "goruntu", Label = Loc.T("Soldan kırp"), Kind = SettingKind.Number, Unit = Loc.T("piksel"), Expert = true,
            Help = Loc.T("Sol kenardan atılacak piksel (boş = kırpma)"), Flag = "crop=w:h:x:y", Keywords = "crop kırp sol elle manuel",
            Get = s => Pixels(s.Picture.CropLeft), Set = (s, v) => s.Picture.CropLeft = Pixels(v), VisibleWhen = IsReencodingVideo
        },
        new()
        {
            Section = "goruntu", Label = Loc.T("Sağdan kırp"), Kind = SettingKind.Number, Unit = Loc.T("piksel"), Expert = true,
            Help = Loc.T("Sağ kenardan atılacak piksel"), Flag = "crop=w:h:x:y", Keywords = "crop kırp sağ elle manuel",
            Get = s => Pixels(s.Picture.CropRight), Set = (s, v) => s.Picture.CropRight = Pixels(v), VisibleWhen = IsReencodingVideo
        },
        new()
        {
            Section = "goruntu", Label = Loc.T("Üstten kırp"), Kind = SettingKind.Number, Unit = Loc.T("piksel"), Expert = true,
            Help = Loc.T("Üst kenardan atılacak piksel"), Flag = "crop=w:h:x:y", Keywords = "crop kırp üst elle manuel",
            Get = s => Pixels(s.Picture.CropTop), Set = (s, v) => s.Picture.CropTop = Pixels(v), VisibleWhen = IsReencodingVideo
        },
        new()
        {
            Section = "goruntu", Label = Loc.T("Alttan kırp"), Kind = SettingKind.Number, Unit = Loc.T("piksel"), Expert = true,
            Help = Loc.T("Alt kenardan atılacak piksel"), Flag = "crop=w:h:x:y", Keywords = "crop kırp alt elle manuel",
            Get = s => Pixels(s.Picture.CropBottom), Set = (s, v) => s.Picture.CropBottom = Pixels(v), VisibleWhen = IsReencodingVideo
        },
        new()
        {
            Section = "goruntu", Label = Loc.T("Döndür"), Kind = SettingKind.Segmented,
            Help = Loc.T("Telefonla yan çekilmiş videolar için"), Flag = "transpose", Keywords = "rotate döndür",
            Options = [new(Loc.T("Yok"), 0), new(Loc.T("90° sağa"), 90), new("180°", 180), new("90° sola", 270)],
            Get = s => s.Picture.Rotate, Set = (s, v) => s.Picture.Rotate = (int)v!, VisibleWhen = IsReencodingVideo
        },
        new()
        {
            Section = "goruntu", Label = Loc.T("Ayna görüntüsü"), Kind = SettingKind.Toggle, OnText = Loc.T("Yatay çevrildi"), OffText = Loc.T("Kapalı"),
            Help = Loc.T("Ön kamerayla çekilen ters yazıları düzeltir"), Flag = "hflip", Keywords = "flip ayna yatay çevir mirror",
            Get = s => s.Picture.FlipHorizontal, Set = (s, v) => s.Picture.FlipHorizontal = v is true, VisibleWhen = IsReencodingVideo
        },
        new()
        {
            Section = "goruntu", Label = Loc.T("Baş aşağı çevir"), Kind = SettingKind.Toggle, Expert = true,
            Help = Loc.T("Görüntüyü dikey eksende ters çevirir"), Flag = "vflip", Keywords = "flip dikey çevir baş aşağı",
            Get = s => s.Picture.FlipVertical, Set = (s, v) => s.Picture.FlipVertical = v is true, VisibleWhen = IsReencodingVideo
        },
        new()
        {
            Section = "goruntu", Label = Loc.T("Geçmeli görüntüyü düzelt"), Kind = SettingKind.Segmented, Expert = true,
            Help = Loc.T("Yalnızca eski TV ve kamera kayıtlarında gerekir"), Flag = "bwdif", Keywords = "deinterlace yadif bwdif",
            Options = Enum((DeinterlaceMode.Off, Loc.T("Kapalı")), (DeinterlaceMode.Auto, Loc.T("Otomatik")), (DeinterlaceMode.Always, Loc.T("Her zaman"))),
            Get = s => s.Picture.Deinterlace, Set = (s, v) => s.Picture.Deinterlace = (DeinterlaceMode)v!, VisibleWhen = IsReencodingVideo
        },
        new()
        {
            Section = "goruntu", Label = Loc.T("Gürültü azaltma"), Kind = SettingKind.Segmented, Expert = true,
            Help = Loc.T("Karanlık ya da eski çekimler için; işlemi yavaşlatır"), Flag = "hqdn3d / nlmeans", Keywords = "denoise gürültü",
            Options = Enum((DenoiseLevel.Off, Loc.T("Kapalı")), (DenoiseLevel.Light, Loc.T("Hafif")), (DenoiseLevel.Medium, Loc.T("Orta")), (DenoiseLevel.Strong, Loc.T("Güçlü"))),
            Get = s => s.Picture.Denoise, Set = (s, v) => s.Picture.Denoise = (DenoiseLevel)v!, VisibleWhen = IsReencodingVideo
        },
        new()
        {
            Section = "goruntu", Label = Loc.T("Ölçekleme yöntemi"), Kind = SettingKind.Dropdown, Expert = true,
            Help = Loc.T("Küçültürken keskinliği belirler"), Flag = "flags=", Keywords = "scaler lanczos bicubic",
            Options = [new(Loc.T("Lanczos (keskin)"), "lanczos"), new("Bicubic", "bicubic"), new(Loc.T("Bilinear (hızlı)"), "bilinear"), new("Spline", "spline")],
            Get = s => s.Picture.Scaler, Set = (s, v) => s.Picture.Scaler = v as string ?? "lanczos", VisibleWhen = IsReencodingVideo
        },

        // ---------------- Filigran
        new()
        {
            Section = "filigran", Label = Loc.T("Logo dosyası"), Kind = SettingKind.File, Placeholder = Loc.T("Bir PNG seçin"),
            FileFilter = Loc.T("Resimler|*.png;*.jpg;*.jpeg;*.webp;*.bmp|Tüm dosyalar|*.*"),
            Help = Loc.T("Saydam arka planlı PNG en iyi sonucu verir (boş = filigran yok)"), Flag = "movie + overlay", Keywords = "watermark filigran logo overlay kanal",
            Get = s => s.Picture.Watermark.Path, Set = (s, v) => s.Picture.Watermark.Path = v as string ?? "", VisibleWhen = IsReencodingVideo
        },
        new()
        {
            Section = "filigran", Label = Loc.T("Konum"), Kind = SettingKind.Segmented,
            Help = Loc.T("Logonun videonun neresinde duracağı"), Flag = "overlay=x:y", Keywords = "watermark filigran konum köşe",
            Options = Enum((WatermarkPosition.TopLeft, Loc.T("Sol üst")), (WatermarkPosition.TopRight, Loc.T("Sağ üst")), (WatermarkPosition.BottomLeft, Loc.T("Sol alt")),
                           (WatermarkPosition.BottomRight, Loc.T("Sağ alt")), (WatermarkPosition.Center, Loc.C("konum", "Orta"))),
            Get = s => s.Picture.Watermark.Position, Set = (s, v) => s.Picture.Watermark.Position = (WatermarkPosition)v!, VisibleWhen = HasWatermark
        },
        new()
        {
            Section = "filigran", Label = Loc.T("Boyut"), Kind = SettingKind.Slider, Min = 3, Max = 60, Unit = "%", LowLabel = Loc.T("Küçük"), HighLabel = Loc.T("Büyük"),
            Help = Loc.T("Logonun genişliği, video genişliğinin yüzdesi olarak"), Flag = "scale=", Keywords = "watermark filigran boyut genişlik",
            Get = s => s.Picture.Watermark.WidthPercent, Set = (s, v) => s.Picture.Watermark.WidthPercent = (double)v!, VisibleWhen = HasWatermark
        },
        new()
        {
            Section = "filigran", Label = Loc.T("Görünürlük"), Kind = SettingKind.Slider, Min = 10, Max = 100, Unit = "%", LowLabel = Loc.T("Soluk"), HighLabel = Loc.T("Tam görünür"),
            Help = Loc.T("Düşük değer logoyu saydamlaştırır"), Flag = "colorchannelmixer=aa=", Keywords = "watermark filigran opacity saydamlık",
            Get = s => s.Picture.Watermark.Opacity, Set = (s, v) => s.Picture.Watermark.Opacity = (double)v!, VisibleWhen = HasWatermark
        },
        new()
        {
            Section = "filigran", Label = Loc.T("Kenar boşluğu"), Kind = SettingKind.Slider, Min = 0, Max = 15, Unit = "%", LowLabel = Loc.T("Kenara yapışık"), HighLabel = Loc.T("İçeride"), Expert = true,
            Help = Loc.T("Kenardan uzaklık, video genişliğinin yüzdesi olarak"), Flag = "overlay=W-w-N", Keywords = "watermark filigran margin boşluk",
            Get = s => s.Picture.Watermark.MarginPercent, Set = (s, v) => s.Picture.Watermark.MarginPercent = (double)v!,
            VisibleWhen = s => HasWatermark(s) && s.Picture.Watermark.Position != WatermarkPosition.Center
        },

        // ---------------- Renk
        new()
        {
            Section = "renk", Label = Loc.T("HDR’yi koru"), Kind = SettingKind.Toggle,
            Help = Loc.T("HDR kaynakta renk bilgisini çıktıya taşır (10-bit HEVC/AV1/VP9)"), Flag = "-color_trc smpte2084", Keywords = "hdr pq hlg",
            Get = s => s.Color.KeepHdr, Set = (s, v) => s.Color.KeepHdr = v is true, VisibleWhen = IsReencodingVideo
        },
        new()
        {
            Section = "renk", Label = Loc.T("HDR’yi normal görüntüye çevir"), Kind = SettingKind.Toggle,
            Help = Loc.T("HDR desteklemeyen ekranlarda soluk görünmeyi önler (yalnızca HDR kaynakta çalışır)"), Flag = "zscale + tonemap", Keywords = "sdr tonemap hdr",
            Get = s => s.Color.ToneMapToSdr, Set = (s, v) => s.Color.ToneMapToSdr = v is true, VisibleWhen = IsReencodingVideo
        },
        new()
        {
            Section = "renk", Label = Loc.T("Ton eşleme yöntemi"), Kind = SettingKind.Segmented, Expert = true,
            Help = Loc.T("Hable çoğu içerikte doğal görünür"), Flag = "tonemap=", Keywords = "tonemap hable mobius reinhard",
            Options = [new("Hable", "hable"), new("Mobius", "mobius"), new("Reinhard", "reinhard"), new("Clip", "clip")],
            Get = s => s.Color.ToneMapAlgorithm, Set = (s, v) => s.Color.ToneMapAlgorithm = v as string ?? "hable",
            VisibleWhen = s => IsReencodingVideo(s) && s.Color.ToneMapToSdr
        },

        // ---------------- Ses
        new()
        {
            Section = "ses", Label = Loc.T("Ses parçaları"), Kind = SettingKind.Segmented,
            Help = Loc.T("Çok dilli dosyalarda hangi seslerin çıktıya gireceği"), Flag = "-map 0:a", Keywords = "track dil language parça dublaj",
            Options = Enum((AudioTrackSelection.All, Loc.T("Tümü")), (AudioTrackSelection.FirstOnly, Loc.T("Yalnızca ilki")), (AudioTrackSelection.ByLanguage, Loc.T("Dile göre"))),
            Get = s => s.Audio.Tracks, Set = (s, v) => s.Audio.Tracks = (AudioTrackSelection)v!, VisibleWhen = HasAudio
        },
        new()
        {
            Section = "ses", Label = Loc.T("Ses dilleri"), Kind = SettingKind.Text, Placeholder = "tr, en",
            Help = Loc.T("Virgülle ayırın. İlk yazdığınız dil açılışta çalan parça olur; dosyada yoksa ilk ses alınır"), Flag = "-map 0:a:m:language", Keywords = "track dil language türkçe ingilizce tr en",
            Get = s => s.Audio.Languages, Set = (s, v) => s.Audio.Languages = v as string ?? "",
            VisibleWhen = s => HasAudio(s) && s.Audio.Tracks == AudioTrackSelection.ByLanguage
        },
        new()
        {
            Section = "ses", Label = "Codec", Kind = SettingKind.Dropdown,
            Help = Loc.T("AAC her yerde çalışır, Opus en verimlisidir; ev sineması için AC-3, kayıpsız arşiv için FLAC"), Flag = "-c:a", Keywords = "audio codec aac opus flac mp3 ac3 eac3 dolby alac vorbis",
            Options = Enum((AudioCodec.Aac, Loc.T("AAC (en uyumlu)")), (AudioCodec.Opus, Loc.T("Opus (en verimli)")), (AudioCodec.Mp3, "MP3"),
                           (AudioCodec.Ac3, "AC-3 (Dolby Digital)"), (AudioCodec.Eac3, "E-AC-3 (Dolby Digital Plus)"), (AudioCodec.Vorbis, "Vorbis"),
                           (AudioCodec.Flac, Loc.T("FLAC (kayıpsız)")), (AudioCodec.Alac, Loc.T("ALAC (Apple kayıpsız)")), (AudioCodec.Pcm, Loc.T("PCM (sıkıştırılmamış)")),
                           (AudioCodec.Copy, Loc.T("Kopyala (yeniden kodlama yok)")), (AudioCodec.None, Loc.T("Ses yok"))),
            Get = s => s.Audio.Codec, Set = (s, v) => s.Audio.Codec = (AudioCodec)v!, VisibleWhen = HasAudio
        },
        new()
        {
            Section = "ses", Label = Loc.T("Ses kalitesi"), Kind = SettingKind.Segmented,
            Help = Loc.T("Konuşma için 96, müzik için 192+ yeterlidir"), Flag = "-b:a", Keywords = "bitrate kbps",
            Options = [new("64", 64), new("96", 96), new("128", 128), new("160", 160), new("192", 192), new("256", 256), new("320 kbps", 320)],
            Get = s => s.Audio.BitrateKbps, Set = (s, v) => s.Audio.BitrateKbps = (int)v!,
            VisibleWhen = s => HasAudio(s) && s.Audio.Codec is AudioCodec.Aac or AudioCodec.Opus or AudioCodec.Mp3 or AudioCodec.Ac3 or AudioCodec.Eac3 or AudioCodec.Vorbis
        },
        new()
        {
            Section = "ses", Label = Loc.T("Kanallar"), Kind = SettingKind.Segmented,
            Help = Loc.T("5.1 sesi telefonda dinlenecekse stereo'ya indirin"), Flag = "-ac", Keywords = "stereo mono channels kanal",
            Options = [new(Loc.T("Kaynakla aynı"), null), new("Stereo", 2), new("Mono", 1), new("5.1", 6)],
            Get = s => s.Audio.Channels, Set = (s, v) => s.Audio.Channels = v as int?,
            VisibleWhen = IsEncodingAudio
        },
        new()
        {
            Section = "ses", Label = Loc.T("Ses düzeyi"), Kind = SettingKind.Segmented,
            Help = Loc.T("Kısık kayıtları yükseltir; +6 dB yaklaşık iki kat yüksek duyulur. Çok artırmak sesi bozar"), Flag = "volume=", Keywords = "volume gain ses düzeyi yükselt kıs db",
            Options = [new("−12", -12.0), new("−6", -6.0), new("−3", -3.0), new(Loc.T("Aynı"), 0.0), new("+3", 3.0), new("+6", 6.0), new("+12 dB", 12.0)],
            Get = s => s.Audio.GainDb, Set = (s, v) => s.Audio.GainDb = v is double d ? d : 0,
            VisibleWhen = s => IsEncodingAudio(s) && !s.Audio.Normalize
        },
        new()
        {
            Section = "ses", Label = Loc.T("Ses seviyesini eşitle"), Kind = SettingKind.Toggle, OnText = Loc.T("Açık"),
            Help = Loc.T("Videolar arası ses yüksekliği farkını giderir (EBU R128)"), Flag = "loudnorm", Keywords = "loudnorm normalize lufs seviye",
            Get = s => s.Audio.Normalize, Set = (s, v) => s.Audio.Normalize = v is true,
            VisibleWhen = IsEncodingAudio
        },
        new()
        {
            Section = "ses", Label = Loc.T("Hedef ses yüksekliği"), Kind = SettingKind.Segmented,
            Help = Loc.T("YouTube/Spotify −14, podcast −16, yayın −23 LUFS"), Flag = "I=", Keywords = "lufs loudnorm",
            Options = [new("−14 LUFS", -14.0), new("−16 LUFS", -16.0), new("−23 LUFS", -23.0)],
            Get = s => s.Audio.TargetLufs, Set = (s, v) => s.Audio.TargetLufs = (double)v!,
            VisibleWhen = s => IsEncodingAudio(s) && s.Audio.Normalize
        },
        new()
        {
            Section = "ses", Label = Loc.T("Önce ölç, sonra uygula"), Kind = SettingKind.Toggle, Expert = true,
            Help = Loc.T("İki geçişli eşitleme daha doğrudur; ölçüm biraz zaman alır"), Flag = "loudnorm measured_I", Keywords = "loudnorm 2pass",
            Get = s => s.Audio.TwoPassNormalize, Set = (s, v) => s.Audio.TwoPassNormalize = v is true, VisibleWhen = s => IsEncodingAudio(s) && s.Audio.Normalize
        },
        new()
        {
            Section = "ses", Label = Loc.T("Örnekleme hızı"), Kind = SettingKind.Segmented, Expert = true,
            Help = Loc.T("Çoğu video 48 kHz kullanır"), Flag = "-ar", Keywords = "sample rate khz",
            Options = [new(Loc.T("Kaynakla aynı"), null), new("48 kHz", 48000), new("44,1 kHz", 44100)],
            Get = s => s.Audio.SampleRate, Set = (s, v) => s.Audio.SampleRate = v as int?,
            VisibleWhen = IsEncodingAudio
        },

        // ---------------- Altyazı
        new()
        {
            Section = "altyazi", Label = Loc.T("Altyazılar"), Kind = SettingKind.Segmented,
            Help = Loc.T("Videoya yakılan altyazı her oynatıcıda görünür ama kapatılamaz"), Flag = "-c:s / subtitles=", Keywords = "subtitle burn hardsub",
            Options = Enum((SubtitleMode.Keep, Loc.T("Koru")), (SubtitleMode.Drop, Loc.T("Kaldır")), (SubtitleMode.BurnIn, Loc.T("Videoya yak"))),
            Get = s => s.Subtitles.Mode, Set = (s, v) => s.Subtitles.Mode = (SubtitleMode)v!
        },
        new()
        {
            Section = "altyazi", Label = Loc.T("Yanındaki altyazı dosyasını ekle"), Kind = SettingKind.Toggle,
            Help = Loc.T("Aynı adlı .srt / .ass dosyası aranır"), Flag = "-i dosya.srt", Keywords = "srt ass sidecar",
            Get = s => s.Subtitles.IncludeSidecar, Set = (s, v) => s.Subtitles.IncludeSidecar = v is true,
            VisibleWhen = s => s.Subtitles.Mode != SubtitleMode.Drop
        },
        new()
        {
            Section = "altyazi", Label = Loc.T("Altyazı dilleri"), Kind = SettingKind.Text, Placeholder = "tr, en",
            Help = Loc.T("Yalnızca bu dillerdeki gömülü altyazılar alınır; yakarken ilk bulunan dil kullanılır (boş = tümü)"), Flag = "-map 0:s:m:language", Keywords = "subtitle altyazı dil language türkçe tr en",
            Get = s => s.Subtitles.Languages, Set = (s, v) => s.Subtitles.Languages = v as string ?? "",
            VisibleWhen = s => s.Subtitles.Mode != SubtitleMode.Drop
        },

        // ---------------- Meta
        new()
        {
            Section = "meta", Label = Loc.T("Meta veriyi koru"), Kind = SettingKind.Toggle, Help = Loc.T("Başlık, tarih, kamera bilgisi"),
            Flag = "-map_metadata 0", Keywords = "metadata", Get = s => s.Metadata.KeepMetadata, Set = (s, v) => s.Metadata.KeepMetadata = v is true
        },
        new()
        {
            Section = "meta", Label = Loc.T("Bölümleri koru"), Kind = SettingKind.Toggle, Help = Loc.T("Kaynakta bölüm işaretleri varsa"),
            Flag = "-map_chapters 0", Keywords = "chapters bölüm", Get = s => s.Metadata.KeepChapters, Set = (s, v) => s.Metadata.KeepChapters = v is true
        },
        new()
        {
            Section = "meta", Label = Loc.T("Web için hızlı başlat"), Kind = SettingKind.Toggle, Help = Loc.T("Video indirilirken oynamaya başlar (MP4/MOV)"),
            Flag = "-movflags +faststart", Keywords = "faststart moov web", Get = s => s.Metadata.FastStart, Set = (s, v) => s.Metadata.FastStart = v is true
        },

        // ---------------- Özel
        new()
        {
            Section = "ozel", Label = Loc.T("Girişten önce"), Kind = SettingKind.Text, Expert = true, Placeholder = "-analyzeduration 100M",
            Help = Loc.T("-i öncesine eklenir"), Flag = Loc.T("giriş seçenekleri"), Keywords = "custom input",
            Get = s => s.Custom.InputArgs, Set = (s, v) => s.Custom.InputArgs = v as string ?? ""
        },
        new()
        {
            Section = "ozel", Label = Loc.T("Ek video filtresi"), Kind = SettingKind.Text, Expert = true, Placeholder = "eq=saturation=1.08",
            Help = Loc.T("Filtre zincirinin sonuna eklenir"), Flag = "-vf", Keywords = "filter vf custom",
            Get = s => s.Custom.ExtraVideoFilter, Set = (s, v) => s.Custom.ExtraVideoFilter = v as string ?? ""
        },
        new()
        {
            Section = "ozel", Label = Loc.T("Çıkıştan önce"), Kind = SettingKind.Text, Expert = true, Placeholder = "-metadata title=\"Kapadokya\"",
            Help = Loc.T("Çıktı dosya adından hemen önce"), Flag = Loc.T("çıkış seçenekleri"), Keywords = "custom output metadata",
            Get = s => s.Custom.OutputArgs, Set = (s, v) => s.Custom.OutputArgs = v as string ?? ""
        },
    ];

    private static bool IsGif(EncodeSettings s) => s.Container == Container.Gif;

    /// <summary>GIF'te codec satırı gizlidir ama görüntü her zaman yeniden kodlanır.</summary>
    private static bool IsReencodingVideo(EncodeSettings s) =>
        IsGif(s) || (s.Video.Codec is not (VideoCodec.Copy or VideoCodec.None) && !EncodeSettings.IsAudioOnly(s.Container));

    private static bool IsEncodingLossy(EncodeSettings s) =>
        !IsGif(s) && IsReencodingVideo(s) && s.Video.Codec is VideoCodec.H264 or VideoCodec.Hevc or VideoCodec.Av1 or VideoCodec.Vp9;

    private static bool HasAudio(EncodeSettings s) => !IsGif(s);
    private static bool IsEncodingAudio(EncodeSettings s) => HasAudio(s) && s.Audio.Codec is not (AudioCodec.Copy or AudioCodec.None);
    private static bool HasWatermark(EncodeSettings s) => IsReencodingVideo(s) && s.Picture.Watermark.IsEnabled;

    /// <summary>0 piksel "kırpma yok" demektir; kutu boş görünür.</summary>
    private static double? Pixels(int value) => value > 0 ? value : null;
    private static int Pixels(object? value) => value is double d && d > 0 ? (int)Math.Round(d) : 0;
}
