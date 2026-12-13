using FFmpegBatchGui.Core.Models;

namespace FFmpegBatchGui.Core.Presets;

public static class BuiltInPresets
{
    private static readonly Localized<List<Preset>> Table = new(Create);

    /// <summary>Adlar ve açıklamalar arayüz diline göre kurulur; kimlikler (Id) ve etiketler dilden bağımsızdır.</summary>
    public static IReadOnlyList<Preset> All => Table.Value;

    private static List<Preset> Create() =>
    [
        P("youtube-4k-av1", "YouTube 4K · AV1", "Platform", "youtube", Loc.T("Kaynak çözünürlükte AV1, 10-bit, Opus ses, 2 sn anahtar kare."),
            s =>
            {
                s.Container = Container.Mp4;
                s.Video.Codec = VideoCodec.Av1; s.Video.Quality = 28; s.Video.TenBit = true; s.Video.KeyframeSeconds = 2;
                s.Audio.Codec = AudioCodec.Opus; s.Audio.BitrateKbps = 192;
            }),
        P("youtube-1080-h264", "YouTube 1080p · H.264", "Platform", "youtube", Loc.T("En uyumlu yükleme biçimi."),
            s =>
            {
                s.Container = Container.Mp4; s.Picture.MaxHeight = 1080;
                s.Video.Codec = VideoCodec.H264; s.Video.Quality = 20; s.Video.KeyframeSeconds = 2; s.Video.BFrames = 2;
                s.Audio.Codec = AudioCodec.Aac; s.Audio.BitrateKbps = 320;
            }),
        P("discord-10mb", Loc.T("Discord · en fazla 10 MB"), "Platform", "discord", Loc.T("Hedef boyut, iki geçişli x264. Uzun videolar otomatik küçültülür."),
            s =>
            {
                s.Container = Container.Mp4; s.Picture.MaxHeight = 720; s.Picture.MaxFps = 30;
                s.Video.Codec = VideoCodec.H264; s.Video.Backend = EncoderBackend.Cpu;
                s.Video.RateControl = RateControl.TargetSize; s.Video.TargetSizeMb = 9.5; s.Video.TwoPass = true; s.Video.Speed = SpeedPreset.Slow;
                s.Audio.Codec = AudioCodec.Aac; s.Audio.BitrateKbps = 64; s.Audio.Channels = 2; s.Audio.Tracks = AudioTrackSelection.FirstOnly;
                s.Subtitles.Mode = SubtitleMode.Drop;
            }),
        P("instagram-reels", "Instagram Reels", "Platform", "reels", Loc.T("1080 genişlik, 30 fps, H.264."),
            s =>
            {
                s.Container = Container.Mp4; s.Picture.MaxHeight = 1920; s.Picture.MaxFps = 30;
                s.Video.Codec = VideoCodec.H264; s.Video.RateControl = RateControl.AverageBitrate; s.Video.BitrateKbps = 8000;
                s.Audio.Codec = AudioCodec.Aac; s.Audio.BitrateKbps = 192; s.Audio.Channels = 2; s.Audio.Tracks = AudioTrackSelection.FirstOnly;
            }),
        P("dikey-9-16", Loc.T("Dikey video · 9:16 kırp"), "Platform", Tag("dikey", "vertical"), Loc.T("Yatay videoyu ortadan 9:16'ya kırpar: Reels, Shorts ve TikTok için 1080×1920."),
            s =>
            {
                s.Container = Container.Mp4; s.Picture.CropAspect = "9:16"; s.Picture.MaxHeight = 1920; s.Picture.MaxFps = 60;
                s.Video.Codec = VideoCodec.H264; s.Video.Quality = 21; s.Video.KeyframeSeconds = 2;
                s.Audio.Codec = AudioCodec.Aac; s.Audio.BitrateKbps = 192; s.Audio.Channels = 2; s.Audio.Tracks = AudioTrackSelection.FirstOnly;
                s.Subtitles.Mode = SubtitleMode.Drop;
            }),
        P("steam-h264-5m", "Steam · H.264 5 Mbps", "Platform", "steam", Loc.T("Mağaza fragmanı: 1080p, 5 Mbps."),
            s =>
            {
                s.Container = Container.Mp4; s.Picture.MaxHeight = 1080;
                s.Video.Codec = VideoCodec.H264; s.Video.RateControl = RateControl.AverageBitrate; s.Video.BitrateKbps = 5000;
                s.Audio.Codec = AudioCodec.Aac; s.Audio.BitrateKbps = 160; s.Audio.Channels = 2;
            }),
        P("web-vp9", "Web · VP9", "Platform", "web", Loc.T("Site içi oynatma için WebM."),
            s =>
            {
                s.Container = Container.WebM; s.Video.Codec = VideoCodec.Vp9; s.Video.Backend = EncoderBackend.Cpu; s.Video.Quality = 32;
                s.Audio.Codec = AudioCodec.Opus; s.Audio.BitrateKbps = 128;
                s.Metadata.FastStart = false;
            }),
        P("prores-422-hq", "ProRes 422 HQ", Loc.T("Kurgu ara formatı"), "prores", Loc.T("Kurgu programları için; büyük ama hızlı işlenir."),
            s =>
            {
                s.Container = Container.Mov; s.Video.Codec = VideoCodec.ProRes; s.Video.ProResProfile = ProResProfile.Hq;
                s.Audio.Codec = AudioCodec.Pcm; s.Metadata.FastStart = false;
            }),
        P("proxy-prores", Loc.T("Kurgu proxy · ProRes Proxy 720p"), Loc.T("Kurgu ara formatı"), "proxy", Loc.T("Yavaş bilgisayarda akıcı kurgu için."),
            s =>
            {
                s.Container = Container.Mov; s.Picture.MaxHeight = 720; s.Video.Codec = VideoCodec.ProRes; s.Video.ProResProfile = ProResProfile.Proxy;
                s.Audio.Codec = AudioCodec.Pcm;
            }),
        P("dnxhr-hq", "DNxHR HQ", Loc.T("Kurgu ara formatı"), "dnxhr", Loc.T("DaVinci Resolve ve Avid için; Windows'ta ProRes'ten daha yaygın desteklenir."),
            s =>
            {
                s.Container = Container.Mov; s.Video.Codec = VideoCodec.DnxHr; s.Video.DnxHrProfile = DnxHrProfile.Hq;
                s.Audio.Codec = AudioCodec.Pcm; s.Metadata.FastStart = false;
            }),
        // Arşiv küçültme: en çok sıkıştırma, en az kalite kaybı. Kalite her video için ölçülerek bulunur (sabit bir
        // değer kimi videoda gereksiz büyük, kimi videoda bozuk sonuç verir); işlemci kodlayıcıları aynı kalitede
        // ekran kartından belirgin biçimde küçük dosya üretir; ses yeniden kodlanmaz (kayıplıdan kayıplıya çevirmek
        // yer kazandırmadan kalite götürür).
        P("archive-av1-vmaf95", Loc.T("Arşiv küçültme · AV1 (en küçük dosya)"), Loc.T("Arşiv"), Tag("arsivav1", "archiveav1"),
            Loc.T("En çok yer kazandıran seçenek. Kaynaktan ayırt edilemeyen kaliteyi her video için ölçerek bulur (VMAF 95) ve işlemciyle kodlar; yavaştır. Ses, altyazı ve bölümler aynen kopyalanır."),
            s =>
            {
                s.Container = Container.Mkv; s.Video.Codec = VideoCodec.Av1; s.Video.Backend = EncoderBackend.Cpu; s.Video.TenBit = true;
                s.Video.Speed = SpeedPreset.Slow; s.Video.Quality = 30;
                s.Video.RateControl = RateControl.TargetQuality; s.Video.TargetVmaf = 95;
                s.Audio.Codec = AudioCodec.Copy; s.Subtitles.Mode = SubtitleMode.Keep;
            }),
        P("archive-hevc-vmaf95", Loc.T("Arşiv küçültme · HEVC (her cihazda oynar)"), Loc.T("Arşiv"), Tag("arsivhevc", "archivehevc"),
            Loc.T("AV1 oynatamayan televizyon ve telefonlar için. Kaliteyi her video için ölçerek bulur (VMAF 95) ve işlemciyle kodlar. Ses, altyazı ve bölümler aynen kopyalanır."),
            s =>
            {
                s.Container = Container.Mkv; s.Video.Codec = VideoCodec.Hevc; s.Video.Backend = EncoderBackend.Cpu; s.Video.TenBit = true;
                s.Video.Speed = SpeedPreset.Slow; s.Video.Quality = 22;
                s.Video.RateControl = RateControl.TargetQuality; s.Video.TargetVmaf = 95;
                s.Audio.Codec = AudioCodec.Copy; s.Subtitles.Mode = SubtitleMode.Keep;
            }),
        P("archive-hevc-gpu", Loc.T("Arşiv küçültme · hızlı (ekran kartı)"), Loc.T("Arşiv"), Tag("arsivhizli", "archivefast"),
            Loc.T("Çok büyük arşivler için: ekran kartıyla kat kat hızlı biter, ama aynı kalitede dosya işlemciyle kodlanandan büyük olur. Kalite yine ölçülerek bulunur (VMAF 95)."),
            s =>
            {
                s.Container = Container.Mkv; s.Video.Codec = VideoCodec.Hevc; s.Video.TenBit = true;
                s.Video.Speed = SpeedPreset.Slow; s.Video.Quality = 24;
                s.Video.RateControl = RateControl.TargetQuality; s.Video.TargetVmaf = 95;
                s.Audio.Codec = AudioCodec.Copy; s.Subtitles.Mode = SubtitleMode.Keep;
            }),
        P("archive-hevc-10", Loc.T("Arşiv · HEVC 10-bit"), Loc.T("Arşiv"), Tag("arsiv", "archive"), Loc.T("Tüm ses ve altyazılar korunur, MKV."),
            s =>
            {
                s.Container = Container.Mkv; s.Video.Codec = VideoCodec.Hevc; s.Video.Quality = 24; s.Video.TenBit = true; s.Video.Speed = SpeedPreset.Slow;
                s.Audio.Codec = AudioCodec.Copy; s.Subtitles.Mode = SubtitleMode.Keep;
            }),
        P("hedef-kalite-hevc", Loc.T("Hedef kalite · HEVC, VMAF 93"), Loc.T("Arşiv"), Tag("kalite", "quality"), Loc.T("Her video için doğru sıkıştırmayı ölçerek bulur: kaynaktan ayırt edilemeyen en küçük dosya. Kodlamadan önce birkaç dakika ölçüm yapar."),
            s =>
            {
                // Kalite seviyesi (24) aramanın başlangıç değeridir; ffmpeg'de libvmaf yoksa doğrudan o kullanılır.
                s.Container = Container.Mkv; s.Video.Codec = VideoCodec.Hevc; s.Video.TenBit = true; s.Video.Quality = 24;
                s.Video.RateControl = RateControl.TargetQuality; s.Video.TargetVmaf = 93;
                s.Audio.Codec = AudioCodec.Copy; s.Subtitles.Mode = SubtitleMode.Keep;
            }),
        P("lossless-ffv1", Loc.T("Kayıpsız · FFV1"), Loc.T("Arşiv"), Tag("kayipsiz", "lossless"), Loc.T("Birebir kopya, çok büyük dosya."),
            s =>
            {
                s.Container = Container.Mkv; s.Video.Codec = VideoCodec.Ffv1; s.Video.Backend = EncoderBackend.Cpu;
                s.Audio.Codec = AudioCodec.Flac;
            }),
        P("remux-mp4", Loc.T("Yalnızca kapsayıcı değiştir (MKV → MP4)"), Loc.T("Araçlar"), "remux", Loc.T("Yeniden kodlama yok; saniyeler sürer."),
            s =>
            {
                s.Container = Container.Mp4; s.Video.Codec = VideoCodec.Copy; s.Audio.Codec = AudioCodec.Copy;
            }),
        P("gif-480", "GIF · 480p, 15 fps", Loc.T("Araçlar"), "gif", Loc.T("Kısa, sessiz döngüler için. Paleti videonun kendisinden üretir; uzun videoda Başlangıç/Bitiş ile bölüm seçin."),
            s =>
            {
                // Codec ve ses burada yazılmaz: GIF için ikisini de normalleştirici belirler. Böylece bu ön ayardan
                // başlayıp dosya türünü MP4'e çeviren kullanıcı sessiz ya da codec'siz bir dosyayla karşılaşmaz.
                s.Container = Container.Gif; s.Picture.MaxHeight = 480; s.Picture.MaxFps = 15;
                s.Subtitles.Mode = SubtitleMode.Drop; s.Metadata.FastStart = false;
            }),
        P("audio-mp3", Loc.T("Sesi çıkar · MP3 320"), Loc.T("Ses"), Tag("ses", "audio"), Loc.T("Videodan yalnızca ses."),
            s =>
            {
                s.Container = Container.Mp3; s.Video.Codec = VideoCodec.None; s.Audio.Codec = AudioCodec.Mp3; s.Audio.BitrateKbps = 320;
                s.Audio.Tracks = AudioTrackSelection.FirstOnly;
            }),
        P("audio-flac", Loc.T("Sesi çıkar · FLAC"), Loc.T("Ses"), "flac", Loc.T("Kayıpsız ses."),
            s =>
            {
                s.Container = Container.Flac; s.Video.Codec = VideoCodec.None; s.Audio.Codec = AudioCodec.Flac; s.Audio.Tracks = AudioTrackSelection.FirstOnly;
            }),
        P("podcast-opus", "Podcast · Opus mono", Loc.T("Ses"), "podcast", Loc.T("Konuşma için küçük dosya, −16 LUFS."),
            s =>
            {
                s.Container = Container.Opus; s.Video.Codec = VideoCodec.None; s.Audio.Codec = AudioCodec.Opus; s.Audio.BitrateKbps = 48;
                s.Audio.Channels = 1; s.Audio.Normalize = true; s.Audio.TargetLufs = -16; s.Audio.Tracks = AudioTrackSelection.FirstOnly;
            }),
    ];

    /// <summary>
    /// Dosya adına giren etiket ({önayar} / {preset}). Çıktı adında göründüğü için arayüz dilindedir ama çevrilecek
    /// metinler arasında değildir: dosya adında sorun çıkarmayan harflerle yazılmalıdır. Kimlikler dile bağlı değildir.
    /// </summary>
    private static string Tag(string turkish, string english) => Loc.IsTurkish ? turkish : english;

    private static Preset P(string id, string name, string group, string tag, string description, Action<EncodeSettings> configure)
    {
        var s = new EncodeSettings();
        configure(s);
        return new Preset { Id = id, Name = name, Group = group, Tag = tag, Description = description, BuiltIn = true, Settings = s };
    }
}
