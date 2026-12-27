using FFmpegBatchGui.Core.Models;

namespace FFmpegBatchGui.Core.Transcoding;

/// <summary>
/// Kullanıcının seçtiği ayarları kaynak dosyaya ve kapsayıcıya göre geçerli hale getirir.
/// ffmpeg'in "codec not currently supported in container" hatasını kodlamaya başlamadan yakalar
/// ve her düzeltmeyi okunur bir uyarıyla bildirir.
/// </summary>
public static class SettingsNormalizer
{
    public sealed record Result(EncodeSettings Settings, IReadOnlyList<string> Warnings);

    public static Result Normalize(EncodeSettings input, MediaInfo? media)
    {
        var s = input.Clone();
        var w = new List<string>();

        NormalizeMerge(s, media, w);

        // Yalnızca ses kapsayıcıları
        if (EncodeSettings.IsAudioOnly(s.Container))
        {
            s.Video.Codec = VideoCodec.None;
            var forced = s.Container switch
            {
                Container.Mp3 => AudioCodec.Mp3,
                Container.M4a => AudioCodec.Aac,
                Container.Flac => AudioCodec.Flac,
                Container.Opus => AudioCodec.Opus,
                Container.Wav => AudioCodec.Pcm,
                _ => s.Audio.Codec
            };
            // M4A hem AAC hem kayıpsız ALAC taşır.
            var alacInM4a = s.Container == Container.M4a && s.Audio.Codec == AudioCodec.Alac;
            if (s.Audio.Codec != forced && s.Audio.Codec != AudioCodec.Copy && !alacInM4a)
            {
                w.Add(Loc.T("{0} dosyası için ses codec'i {1} yapıldı.", s.Container, forced));
                s.Audio.Codec = forced;
            }
            if (s.Audio.Codec == AudioCodec.None) s.Audio.Codec = forced;
        }

        // GIF'te dosya türü belirleyicidir: codec satırı o sırada gizlidir, bu yüzden daha önce seçilmiş bir codec
        // (ProRes, DNxHR, FFV1) aşağıdaki kurallarla kapsayıcıyı geri çevirmemelidir. Tersine, GIF'ten başka bir
        // türe dönüldüğünde elde kalan GIF codec'i o türü yeniden GIF'e çevirmemelidir.
        if (s.Container == Container.Gif) s.Video.Codec = VideoCodec.Gif;
        else if (s.Video.Codec == VideoCodec.Gif) s.Video.Codec = VideoCodec.H264;

        if (s.Video.Codec == VideoCodec.ProRes && s.Container is not (Container.Mov or Container.Mkv))
        {
            w.Add(Loc.T("ProRes yalnızca MOV/MKV'ye yazılabilir; kapsayıcı MOV yapıldı."));
            s.Container = Container.Mov;
        }
        if (s.Video.Codec == VideoCodec.Ffv1 && s.Container != Container.Mkv)
        {
            w.Add(Loc.T("FFV1 için kapsayıcı MKV yapıldı."));
            s.Container = Container.Mkv;
        }
        if (s.Video.Codec == VideoCodec.DnxHr && s.Container is not (Container.Mov or Container.Mkv))
        {
            w.Add(Loc.T("DNxHR yalnızca MOV/MKV'ye yazılabilir; kapsayıcı MOV yapıldı."));
            s.Container = Container.Mov;
        }
        NormalizeGif(s, media, w);
        if (s.Container == Container.WebM)
        {
            // Kaynak zaten WebM'in taşıyabildiği bir codec'teyse kopyalamak serbesttir.
            var videoCopyOk = s.Video.Codec == VideoCodec.Copy && media?.PrimaryVideo?.Codec is "vp8" or "vp9" or "av1";
            if (s.Video.Codec is not (VideoCodec.Vp9 or VideoCodec.Av1 or VideoCodec.None) && !videoCopyOk)
            {
                w.Add(Loc.T("WebM yalnızca VP9 ve AV1 taşır; video codec'i VP9 yapıldı."));
                s.Video.Codec = VideoCodec.Vp9;
            }
            var audioCopyOk = s.Audio.Codec == AudioCodec.Copy && media is { Audio.Count: > 0 } && TrackSelector.Audio(s, media).All(a => a.Codec is "opus" or "vorbis");
            if (s.Audio.Codec is not (AudioCodec.Opus or AudioCodec.Vorbis or AudioCodec.None) && !audioCopyOk)
            {
                w.Add(Loc.T("WebM için ses codec'i Opus yapıldı."));
                s.Audio.Codec = AudioCodec.Opus;
            }
        }

        var mp4Like = s.Container is Container.Mp4 or Container.M4a;
        if (mp4Like && s.Audio.Codec == AudioCodec.Pcm)
        {
            w.Add(Loc.T("MP4 sıkıştırılmamış PCM ses taşımaz; ses AAC yapıldı."));
            s.Audio.Codec = AudioCodec.Aac;
        }
        if (mp4Like && s.Audio.Codec == AudioCodec.Vorbis)
        {
            w.Add(Loc.T("MP4 içindeki Vorbis sesi çoğu oynatıcı açmaz; ses AAC yapıldı."));
            s.Audio.Codec = AudioCodec.Aac;
        }
        if (s.Container == Container.Mov && s.Audio.Codec is AudioCodec.Opus or AudioCodec.Flac)
        {
            w.Add(Loc.T("MOV {0} ses taşımaz; ses AAC yapıldı.", (s.Audio.Codec == AudioCodec.Opus ? "Opus" : "FLAC")));
            s.Audio.Codec = AudioCodec.Aac;
        }

        NormalizeTracks(s, media, w);

        // Kopyalama: kaynağın codec'i hedef kapsayıcıya yazılamıyorsa ffmpeg daha ilk karede durur.
        if (s.Audio.Codec == AudioCodec.Copy && media is not null && s.Container is not (Container.Mkv or Container.WebM or Container.Gif))
        {
            var blocked = TrackSelector.Audio(s, media).Select(a => a.Codec).FirstOrDefault(c => !CanCopyAudioInto(s.Container, c));
            if (blocked is not null)
            {
                var name = blocked.StartsWith("pcm_", StringComparison.Ordinal) ? "PCM" : CodecNames.Pretty(blocked);
                var fallback = s.Container switch
                {
                    Container.Mp3 => AudioCodec.Mp3,
                    Container.Flac => AudioCodec.Flac,
                    Container.Opus => AudioCodec.Opus,
                    Container.Wav => AudioCodec.Pcm,
                    _ => AudioCodec.Aac
                };
                w.Add(mp4Like
                    ? Loc.T("Kaynaktaki {0} ses MP4'e kopyalanamaz; ses AAC'ye kodlanacak.", name)
                    : Loc.T("Kaynaktaki {0} ses bu dosya türüne kopyalanamaz; ses {1} olarak kodlanacak.", name, fallback.ToString().ToUpperInvariant()));
                s.Audio.Codec = fallback;
            }
        }

        if (s.Audio.Normalize && s.Audio.Codec == AudioCodec.Copy)
        {
            w.Add(Loc.T("Ses kopyalanırken seviye eşitlenemez; eşitleme kapatıldı."));
            s.Audio.Normalize = false;
        }
        if (!double.IsFinite(s.Audio.GainDb)) s.Audio.GainDb = 0;
        s.Audio.GainDb = Math.Clamp(s.Audio.GainDb, -30, 30);
        if (s.Audio.GainDb != 0 && s.Audio.Codec == AudioCodec.Copy)
        {
            w.Add(Loc.T("Ses kopyalanırken ses düzeyi değiştirilemez; düzey ayarı uygulanmayacak."));
            s.Audio.GainDb = 0;
        }

        NormalizePicture(s, media, w);

        if (s.Video.Codec == VideoCodec.Copy)
        {
            var p = s.Picture;
            var edits = p.MaxHeight is not null || p.AutoCrop || p.MaxFps is not null || p.Rotate != 0 || p.Denoise != DenoiseLevel.Off
                        || p.FlipHorizontal || p.FlipVertical || p.CropLeft + p.CropRight + p.CropTop + p.CropBottom > 0 || p.CropAspect is not null
                        || p.Watermark.IsEnabled || s.Color.ToneMapToSdr || s.Subtitles.Mode == SubtitleMode.BurnIn;
            if (edits)
                w.Add(Loc.T("Video kopyalanırken boyut, kırpma, filtre, filigran ve altyazı yakma uygulanamaz."));
        }

        NormalizeTrim(s, media, w);
        NormalizeSpeedAndFades(s, media, w);

        if (s.Subtitles.Mode == SubtitleMode.Keep && media is { Subtitles.Count: > 0 } && TrackSelector.ParseLanguages(s.Subtitles.Languages) is { Count: > 0 } subLangs
            && TrackSelector.Subtitles(s, media).Count == 0 && s.Container is Container.Mkv or Container.Mp4 or Container.Mov or Container.WebM)
            w.Add(Loc.T("Kaynakta “{0}” dilinde uygun altyazı yok; gömülü altyazı eklenmeyecek.", string.Join(", ", subLangs)));

        if (s.Subtitles.Mode == SubtitleMode.BurnIn && media is { Subtitles.Count: > 0 } && !media.Subtitles.Any(x => x.IsText))
            w.Add(Loc.T("Kaynaktaki altyazılar resim tabanlı (PGS/DVD); videoya yalnızca metin altyazılar ve yanındaki .srt/.ass dosyası yakılabilir."));

        var v = media?.PrimaryVideo;
        if (v is not null && s.Video.Codec is not (VideoCodec.Copy or VideoCodec.None))
        {
            if (v.IsHdr && !s.Color.ToneMapToSdr)
            {
                var hdrCapable = s.Video.Codec is VideoCodec.Hevc or VideoCodec.Av1 or VideoCodec.Vp9 or VideoCodec.ProRes or VideoCodec.Ffv1 or VideoCodec.DnxHr;
                if (!hdrCapable)
                    w.Add(Loc.T("Kaynak HDR ama seçilen codec HDR taşımaz; renkler soluk görünebilir. “HDR’yi normal görüntüye çevir” önerilir."));
                else if (s.Color.KeepHdr && !s.Video.TenBit && s.Video.Codec is VideoCodec.Hevc or VideoCodec.Av1 or VideoCodec.Vp9)
                {
                    w.Add(Loc.T("HDR'nin korunması için 10-bit açıldı."));
                    s.Video.TenBit = true;
                }
            }
            if (!v.IsHdr && s.Color.ToneMapToSdr)
                s.Color.ToneMapToSdr = false; // SDR kaynağa ton eşleme anlamsız
        }

        // HDR bloğu 10-bit'i açabildiği için codec seçenekleri ondan sonra ayıklanır.
        NormalizeEncoderOptions(s, w);
        NormalizeTargetQuality(s, media, w);

        if (s.Video.RateControl == RateControl.TargetSize && media is not null && media.Duration.TotalSeconds > 0)
        {
            var kbps = TargetSizeCalculator.VideoKbps(s, media);
            var v0 = media.PrimaryVideo;
            if (v0 is not null && s.Video.Codec is not (VideoCodec.Copy or VideoCodec.None or VideoCodec.Gif))
            {
                var h = PictureGeometry.Compute(s, v0).Height;
                var minKbps = h >= 1000 ? 1500 : h >= 700 ? 800 : 300;
                if (kbps < minKbps)
                    w.Add(Loc.T("Hedef boyut bu süre için çok küçük: video ≈ {0} kbps kalıyor. Daha düşük çözünürlük ya da daha büyük hedef önerilir.", kbps));
            }
        }

        WarnAboutLostStreams(s, media, w);
        return new Result(s, w);
    }

    /// <summary>
    /// Çıktıya taşınmayan akışları söyler. Orijinalin yerine yazılan bir arşivde kapak resmi ya da kamera telemetrisi
    /// sessizce kaybolmamalıdır. Sesi ayrı dosyaya çıkarmak ve GIF yapmak zaten yalnızca bir bölümünü almaktır.
    /// </summary>
    private static void WarnAboutLostStreams(EncodeSettings s, MediaInfo? media, List<string> w)
    {
        if (media is null || s.Container == Container.Gif) return;
        if (media.HasVideo && (s.Video.Codec == VideoCodec.None || EncodeSettings.IsAudioOnly(s.Container))) return;

        if (media.CoverArt is not null)
            w.Add(Loc.T("Dosyaya gömülü kapak resmi çıktıya taşınmayacak."));
        if (media.DataStreamCount > 0)
            w.Add(Loc.T("Kaynaktaki {0} veri akışı (kamera telemetrisi, GPS gibi) çıktıya taşınmayacak.", media.DataStreamCount));
        if (media.AttachmentCount > 0 && s.Subtitles.Mode == SubtitleMode.Keep && !TrackSelector.KeepsAttachments(s, media))
            w.Add(Loc.T("Kaynağa gömülü {0} ek dosya (çoğunlukla altyazı yazı tipleri) çıktıya taşınmayacak; ekleri yalnızca MKV taşır.", media.AttachmentCount));
    }

    /// <summary>
    /// "Hedef kalite" yalnızca kalite ayarı olan kodlayıcılarda (H.264, HEVC, AV1, VP9) aranabilir. Diğerlerinde
    /// (ProRes, DNxHR, FFV1, GIF, kopyalama) kalite kontrolü zaten kullanılmaz; ayar sessizce sabit kaliteye döner.
    /// </summary>
    private static void NormalizeTargetQuality(EncodeSettings s, MediaInfo? media, List<string> w)
    {
        var vs = s.Video;
        if (!double.IsFinite(vs.TargetVmaf)) vs.TargetVmaf = QualitySearch.DefaultTarget;
        vs.TargetVmaf = Math.Clamp(vs.TargetVmaf, QualitySearch.MinTarget, QualitySearch.MaxTarget);
        if (vs.RateControl != RateControl.TargetQuality) return;

        if (vs.Codec is not (VideoCodec.H264 or VideoCodec.Hevc or VideoCodec.Av1 or VideoCodec.Vp9))
        {
            vs.RateControl = RateControl.ConstantQuality;
            return;
        }
        // Örnek almak için videonun ortasına atlamak gerekir; farklı biçimli parçalar ise tek bir filtre grafiğinde
        // baştan sona okunur. Her deneme bütün parçaları yeniden çözmek olurdu.
        if (media is { IsMerged: true, Merge: MergeMode.Filter })
        {
            w.Add(Loc.T("Farklı biçimdeki dosyalar birleştirilirken hedef kalite aranamaz; “Kalite seviyesi”ndeki değer kullanılacak."));
            vs.RateControl = RateControl.ConstantQuality;
        }
    }

    /// <summary>
    /// Codec değiştirildiğinde önceki codec'e ait seçenekler ayarlarda kalır (ör. H.264'e dönülünce "main10").
    /// ffmpeg bunları reddedip kodlamayı başlatmaz; burada ayıklanır.
    /// </summary>
    private static void NormalizeEncoderOptions(EncodeSettings s, List<string> w)
    {
        var vs = s.Video;
        switch (vs.Codec)
        {
            case VideoCodec.H264:
                if (vs.TenBit)
                {
                    w.Add(Loc.T("H.264'te 10-bit çoğu cihazda oynatılmaz ve ekran kartı kodlayıcıları desteklemez; 8-bit kullanılacak. 10-bit için HEVC ya da AV1 seçin."));
                    vs.TenBit = false;
                }
                if (vs.Profile is not (null or "" or "baseline" or "main" or "high"))
                {
                    w.Add(Loc.T("“{0}” profili H.264'te yok; profil otomatik seçilecek.", vs.Profile));
                    vs.Profile = null;
                }
                break;

            case VideoCodec.Hevc:
                if (vs.Profile is not (null or "" or "main" or "main10"))
                {
                    w.Add(Loc.T("“{0}” profili HEVC'de yok; profil otomatik seçilecek.", vs.Profile));
                    vs.Profile = null;
                }
                else if (vs.Profile == "main10" && !vs.TenBit)
                {
                    w.Add(Loc.T("main10 profili için 10-bit açıldı."));
                    vs.TenBit = true;
                }
                else if (vs.Profile == "main" && vs.TenBit)
                {
                    w.Add(Loc.T("10-bit HEVC main10 profili gerektirir; profil otomatik seçilecek."));
                    vs.Profile = null;
                }
                break;

            default:
                // AV1, VP9, ProRes, FFV1: -profile:v adları farklıdır ya da yoktur
                vs.Profile = null;
                break;
        }
        if (string.IsNullOrWhiteSpace(vs.Profile)) vs.Profile = null;
        if (string.IsNullOrWhiteSpace(vs.Tune)) vs.Tune = null;
        if (vs.BFrames is < 0) vs.BFrames = null;
        if (vs.Lookahead is < 0) vs.Lookahead = null;
        if (vs.KeyframeSeconds is <= 0) vs.KeyframeSeconds = null;
        if (s.Picture.Rotate is not (0 or 90 or 180 or 270)) s.Picture.Rotate = 0;
    }

    /// <summary>
    /// GIF ayrı bir dünyadır: ses ve gömülü altyazı taşımaz, 256 renkle sınırlıdır ve kare aralığı saniyenin
    /// yüzde biri cinsinden yazılır. Burada o sınırlara çekilir.
    /// </summary>
    private static void NormalizeGif(EncodeSettings s, MediaInfo? media, List<string> w)
    {
        if (s.Container != Container.Gif) return;

        s.Video.Backend = EncoderBackend.Cpu;
        s.Video.TenBit = false;
        s.Audio.Codec = AudioCodec.None;
        if (s.Subtitles.Mode == SubtitleMode.Keep) s.Subtitles.Mode = SubtitleMode.Drop;
        s.Subtitles.IncludeSidecar = s.Subtitles.Mode == SubtitleMode.BurnIn;

        if (s.Picture.MaxFps is null)
        {
            w.Add(Loc.T("GIF için kare hızı 15 yapıldı; “Görüntü → Kare hızı” ile değiştirebilirsiniz."));
            s.Picture.MaxFps = 15;
        }
        else if (s.Picture.MaxFps > 50) s.Picture.MaxFps = 50;

        var v = media?.PrimaryVideo;
        if (v is null) return;
        // HDR renkleri 256 renkli palete ton eşlemeden indirilirse görüntü soluk çıkar.
        if (v.IsHdr) s.Color.ToneMapToSdr = true;
        if (PictureGeometry.Compute(s, v).Height > 720)
            w.Add(Loc.T("GIF bu çözünürlükte çok büyük olur; “Görüntü → Çözünürlük” ile 480p ya da 720p seçmeniz önerilir."));
        var seconds = TargetSizeCalculator.EffectiveDuration(s, media!).TotalSeconds;
        if (seconds > 30)
            w.Add(Loc.T("GIF {0:0} saniye sürecek ve çok büyük olacak; “Genel → Başlangıç/Bitiş” ile kısa bir bölüm seçin.", seconds));
    }

    /// <summary>
    /// Birden çok dosya tek çıktıda birleştirilirken geçerli olmayan seçenekler. En başta çalışır ki "kopyala"
    /// yerine konan codec, ardından gelen kapsayıcı kurallarından (WebM → VP9 gibi) geçsin.
    /// </summary>
    private static void NormalizeMerge(EncodeSettings s, MediaInfo? media, List<string> w)
    {
        if (media is not { IsMerged: true }) return;

        // Altyazı yakma tek dosyanın zamanlarına bakar; birleşmiş görüntüde ikinci parçadan itibaren kayar.
        if (s.Subtitles.Mode == SubtitleMode.BurnIn)
        {
            w.Add(Loc.T("Birleştirilen dosyalarda altyazı videoya yakılamaz; altyazılar çıkarıldı."));
            s.Subtitles.Mode = SubtitleMode.Drop;
        }
        s.Subtitles.IncludeSidecar = false;

        if (media.Merge != MergeMode.Filter) return;

        // Buradan sonrası farklı biçimli parçalar: hepsi ortak boyuta getirilip yeniden kodlanır.
        var why = media.MergeDifference is { } reason ? $" ({reason})" : "";
        if (s.Video.Codec == VideoCodec.Copy && media.HasVideo)
        {
            w.Add(Loc.T("Dosyalar aynı biçimde değil{0}; kopyalanarak birleştirilemez. Video H.264 olarak yeniden kodlanacak.", why));
            s.Video.Codec = VideoCodec.H264;
        }
        if (s.Audio.Codec == AudioCodec.Copy)
        {
            var fallback = s.Container switch
            {
                Container.Mp3 => AudioCodec.Mp3,
                Container.Flac => AudioCodec.Flac,
                Container.Opus or Container.WebM => AudioCodec.Opus,
                Container.Wav => AudioCodec.Pcm,
                _ => AudioCodec.Aac
            };
            if (!media.HasVideo || s.Video.Codec == VideoCodec.None)
                w.Add(Loc.T("Dosyalar aynı biçimde değil{0}; ses kopyalanarak birleştirilemez, {1} olarak kodlanacak.", why, fallback.ToString().ToUpperInvariant()));
            s.Audio.Codec = fallback;
        }
        if (s.Picture.AutoCrop)
        {
            w.Add(Loc.T("Farklı boyutlu dosyalar birleştirilirken siyah bantlar otomatik kırpılamaz; otomatik kırpma kapatıldı."));
            s.Picture.AutoCrop = false;
        }
        // Çıktıda tek ses parçası olur ve gömülü altyazılar filtreden geçemez.
        if (s.Subtitles.Mode == SubtitleMode.Keep) s.Subtitles.Mode = SubtitleMode.Drop;
        if (s.Audio.Tracks == AudioTrackSelection.All) s.Audio.Tracks = AudioTrackSelection.FirstOnly;
        // Ses ölçümü tek bir girişten yapılır; burada giriş birden çoktur. Tek geçişli eşitleme kullanılır.
        s.Audio.TwoPassNormalize = false;
        s.Video.HardwareDecode = false;
    }

    private static void NormalizeTracks(EncodeSettings s, MediaInfo? media, List<string> w)
    {
        if (s.Audio.Tracks == AudioTrackSelection.ByLanguage)
        {
            var wanted = TrackSelector.ParseLanguages(s.Audio.Languages);
            if (wanted.Count == 0)
            {
                w.Add(Loc.T("Ses dili yazılmadı; tüm ses parçaları alınacak."));
                s.Audio.Tracks = AudioTrackSelection.All;
            }
            else if (media is not null && s.Audio.Codec != AudioCodec.None && TrackSelector.AudioLanguageMissing(s, media))
                w.Add(Loc.T("Kaynakta “{0}” dilinde ses yok; ilk ses parçası kullanılacak.", string.Join(", ", wanted)));
        }
    }

    /// <summary>
    /// Kaynaktaki ses codec'i hedef dosya türüne yeniden kodlamadan yazılabilir mi? Yazılamıyorsa ffmpeg
    /// "codec not currently supported in container" diyerek durur. MKV her şeyi taşıdığı için buraya gelmez.
    /// </summary>
    private static bool CanCopyAudioInto(Container container, string codec)
    {
        var pcm = codec.StartsWith("pcm_", StringComparison.Ordinal);
        switch (container)
        {
            case Container.Mp3: return codec == "mp3";
            case Container.Flac: return codec == "flac";
            case Container.Opus: return codec == "opus";
            case Container.Wav: return pcm && codec is not ("pcm_bluray" or "pcm_dvd");
            case Container.M4a: return codec is "aac" or "alac" or "ac3";
        }

        // MP4 ve MOV
        if (pcm) return container == Container.Mov && codec is not ("pcm_bluray" or "pcm_dvd");
        if (codec.StartsWith("wma", StringComparison.Ordinal) || codec.StartsWith("adpcm_", StringComparison.Ordinal)) return false;
        if (codec is "truehd" or "mlp" or "cook" or "ra_144" or "ra_288" or "sipr" or "wavpack" or "tta" or "ape") return false;
        if (container == Container.Mov) return codec is not ("opus" or "flac" or "dts");
        return true;
    }

    private static void NormalizePicture(EncodeSettings s, MediaInfo? media, List<string> w)
    {
        var p = s.Picture;
        p.CropLeft = Math.Max(0, p.CropLeft);
        p.CropRight = Math.Max(0, p.CropRight);
        p.CropTop = Math.Max(0, p.CropTop);
        p.CropBottom = Math.Max(0, p.CropBottom);
        if (string.IsNullOrWhiteSpace(p.CropAspect)) p.CropAspect = null;
        else if (PictureGeometry.ParseAspect(p.CropAspect) is null)
        {
            w.Add(Loc.T("“{0}” geçerli bir en-boy oranı değil (örnek: 9:16); orana göre kırpma uygulanmayacak.", p.CropAspect));
            p.CropAspect = null;
        }

        var v = media?.PrimaryVideo;
        if (v is not null && PictureGeometry.Compute(s, v).ManualCropRejected)
        {
            w.Add(Loc.T("Elle kırpma {0}×{1} görüntüde bir şey bırakmıyor; kırpma uygulanmayacak.", v.DisplayWidth, v.DisplayHeight));
            p.CropLeft = p.CropRight = p.CropTop = p.CropBottom = 0;
        }

        var wm = p.Watermark;
        wm.Path = wm.Path?.Trim().Trim('"') ?? "";
        wm.WidthPercent = double.IsFinite(wm.WidthPercent) ? Math.Clamp(wm.WidthPercent, 1, 100) : 15;
        wm.Opacity = double.IsFinite(wm.Opacity) ? Math.Clamp(wm.Opacity, 5, 100) : 100;
        wm.MarginPercent = double.IsFinite(wm.MarginPercent) ? Math.Clamp(wm.MarginPercent, 0, 25) : 2;
    }

    private static void NormalizeSpeedAndFades(EncodeSettings s, MediaInfo? media, List<string> w)
    {
        if (!double.IsFinite(s.Speed) || s.Speed <= 0) s.Speed = 1;
        if (s.Speed is < 0.25 or > 4)
        {
            s.Speed = Math.Clamp(s.Speed, 0.25, 4);
            w.Add(Loc.T("Hız 0,25× ile 4× arasında olabilir; {0:0.##}× kullanılacak.", s.Speed));
        }
        if (s.ChangesSpeed)
        {
            var videoCopied = s.Video.Codec == VideoCodec.Copy && !EncodeSettings.IsAudioOnly(s.Container) && media?.HasVideo != false;
            if (videoCopied || s.Audio.Codec == AudioCodec.Copy)
            {
                w.Add(Loc.T("Hız değişikliği yeniden kodlama gerektirir; kopyalama seçiliyken hız değiştirilmeyecek."));
                s.Speed = 1;
            }
            else if (s.Subtitles.Mode == SubtitleMode.Keep)
            {
                // Gömülü altyazının zamanı videoyla birlikte ölçeklenemez; yanlış saniyede çıkan altyazı hiç olmamasından kötüdür.
                if (media is { Subtitles.Count: > 0 })
                    w.Add(Loc.T("Hız değişince gömülü altyazıların zamanı kayar; altyazılar çıkarıldı. Görünmesini istiyorsanız “Videoya yak” seçin."));
                s.Subtitles.Mode = SubtitleMode.Drop;
            }
        }
        else s.Speed = 1;

        if (!double.IsFinite(s.FadeIn) || s.FadeIn < 0) s.FadeIn = 0;
        if (!double.IsFinite(s.FadeOut) || s.FadeOut < 0) s.FadeOut = 0;
        if (s.FadeIn + s.FadeOut <= 0) return;

        var videoOut = s.Video.Codec is not (VideoCodec.Copy or VideoCodec.None) && !EncodeSettings.IsAudioOnly(s.Container);
        var audioOut = s.Audio.Codec is not (AudioCodec.Copy or AudioCodec.None);
        if (!videoOut && !audioOut)
        {
            w.Add(Loc.T("Karartma yeniden kodlama gerektirir; kopyalama seçiliyken uygulanmayacak."));
            s.FadeIn = s.FadeOut = 0;
        }
        else if (media is not null && media.Duration > TimeSpan.Zero
                 && s.FadeIn + s.FadeOut > TargetSizeCalculator.EffectiveDuration(s, media).TotalSeconds)
        {
            w.Add(Loc.T("Açılış ve kapanış karartması toplamı videodan uzun; karartma uygulanmayacak."));
            s.FadeIn = s.FadeOut = 0;
        }
    }

    private static void NormalizeTrim(EncodeSettings s, MediaInfo? media, List<string> w)
    {
        if (s.TrimStart is <= 0) s.TrimStart = null;
        if (s.TrimEnd is <= 0) s.TrimEnd = null;
        var total = media?.Duration.TotalSeconds ?? 0;

        if (s.TrimStart is double start && total > 0 && start >= total)
        {
            w.Add(Loc.T("Başlangıç saniyesi videonun süresinden büyük; kırpma uygulanmayacak."));
            s.TrimStart = null;
            s.TrimEnd = null;
        }
        if (s.TrimEnd is double end && end <= (s.TrimStart ?? 0))
        {
            w.Add(Loc.T("Bitiş saniyesi başlangıçtan önce; video sonuna kadar dönüştürülecek."));
            s.TrimEnd = null;
        }
    }
}
