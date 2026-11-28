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
            if (s.Audio.Codec != forced && s.Audio.Codec != AudioCodec.Copy)
            {
                w.Add($"{s.Container} dosyası için ses codec'i {forced} yapıldı.");
                s.Audio.Codec = forced;
            }
            if (s.Audio.Codec == AudioCodec.None) s.Audio.Codec = forced;
        }

        if (s.Video.Codec == VideoCodec.ProRes && s.Container is not (Container.Mov or Container.Mkv))
        {
            w.Add("ProRes yalnızca MOV/MKV'ye yazılabilir; kapsayıcı MOV yapıldı.");
            s.Container = Container.Mov;
        }
        if (s.Video.Codec == VideoCodec.Ffv1 && s.Container != Container.Mkv)
        {
            w.Add("FFV1 için kapsayıcı MKV yapıldı.");
            s.Container = Container.Mkv;
        }
        if (s.Container == Container.WebM)
        {
            if (s.Video.Codec is not (VideoCodec.Vp9 or VideoCodec.Av1 or VideoCodec.None))
            {
                w.Add("WebM yalnızca VP9 ve AV1 taşır; video codec'i VP9 yapıldı.");
                s.Video.Codec = VideoCodec.Vp9;
            }
            if (s.Audio.Codec is not (AudioCodec.Opus or AudioCodec.None))
            {
                w.Add("WebM için ses codec'i Opus yapıldı.");
                s.Audio.Codec = AudioCodec.Opus;
            }
        }

        var mp4Like = s.Container is Container.Mp4 or Container.M4a;
        if (mp4Like && s.Audio.Codec == AudioCodec.Pcm)
        {
            w.Add("MP4 sıkıştırılmamış PCM ses taşımaz; ses AAC yapıldı.");
            s.Audio.Codec = AudioCodec.Aac;
        }
        if (mp4Like && s.Audio.Codec == AudioCodec.Copy && media?.Audio.Any(a => a.Codec.StartsWith("pcm_", StringComparison.Ordinal)) == true)
        {
            w.Add("Kaynaktaki PCM ses MP4'e kopyalanamaz; ses AAC'ye kodlanacak.");
            s.Audio.Codec = AudioCodec.Aac;
        }

        if (s.Audio.Normalize && s.Audio.Codec == AudioCodec.Copy)
        {
            w.Add("Ses kopyalanırken seviye eşitlenemez; eşitleme kapatıldı.");
            s.Audio.Normalize = false;
        }

        if (s.Video.Codec == VideoCodec.Copy)
        {
            var p = s.Picture;
            if (p.MaxHeight is not null || p.AutoCrop || p.MaxFps is not null || p.Rotate != 0 || p.Denoise != DenoiseLevel.Off || s.Color.ToneMapToSdr || s.Subtitles.Mode == SubtitleMode.BurnIn)
                w.Add("Video kopyalanırken boyut, kırpma, filtre ve altyazı yakma uygulanamaz.");
        }

        var v = media?.PrimaryVideo;
        if (v is not null && s.Video.Codec is not (VideoCodec.Copy or VideoCodec.None))
        {
            if (v.IsHdr && !s.Color.ToneMapToSdr)
            {
                var hdrCapable = s.Video.Codec is VideoCodec.Hevc or VideoCodec.Av1 or VideoCodec.Vp9 or VideoCodec.ProRes or VideoCodec.Ffv1;
                if (!hdrCapable)
                    w.Add("Kaynak HDR ama seçilen codec HDR taşımaz; renkler soluk görünebilir. “HDR’yi normal görüntüye çevir” önerilir.");
                else if (s.Color.KeepHdr && !s.Video.TenBit && s.Video.Codec is VideoCodec.Hevc or VideoCodec.Av1 or VideoCodec.Vp9)
                {
                    w.Add("HDR'nin korunması için 10-bit açıldı.");
                    s.Video.TenBit = true;
                }
            }
            if (!v.IsHdr && s.Color.ToneMapToSdr)
                s.Color.ToneMapToSdr = false; // SDR kaynağa ton eşleme anlamsız
        }

        if (s.Video.RateControl == RateControl.TargetSize && media is not null && media.Duration.TotalSeconds > 0)
        {
            var kbps = TargetSizeCalculator.VideoKbps(s, media);
            var v0 = media.PrimaryVideo;
            if (v0 is not null)
            {
                var h = Math.Min(v0.Height, s.Picture.MaxHeight ?? v0.Height);
                var minKbps = h >= 1000 ? 1500 : h >= 700 ? 800 : 300;
                if (kbps < minKbps)
                    w.Add($"Hedef boyut bu süre için çok küçük: video ≈ {kbps} kbps kalıyor. Daha düşük çözünürlük ya da daha büyük hedef önerilir.");
            }
        }

        return new Result(s, w);
    }
}
