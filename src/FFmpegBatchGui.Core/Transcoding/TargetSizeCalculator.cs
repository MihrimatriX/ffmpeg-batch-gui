using FFmpegBatchGui.Core.Models;

namespace FFmpegBatchGui.Core.Transcoding;

public static class TargetSizeCalculator
{
    /// <summary>Kapsayıcı başlıkları ve indeks için ayrılan pay.</summary>
    public const double ContainerOverhead = 0.03;

    /// <summary>Çıktının süresi: kırpma ve hız değişimi uygulanmış.</summary>
    public static TimeSpan EffectiveDuration(EncodeSettings s, MediaInfo media)
    {
        var start = s.TrimStart ?? 0;
        var end = s.TrimEnd is > 0 ? Math.Min(s.TrimEnd.Value, media.Duration.TotalSeconds) : media.Duration.TotalSeconds;
        var speed = s.ChangesSpeed ? s.Speed : 1;
        return TimeSpan.FromSeconds(Math.Max(0.1, (end - start) / speed));
    }

    public static int AudioKbpsTotal(EncodeSettings s, MediaInfo media)
    {
        var tracks = TrackSelector.Audio(s, media);
        if (tracks.Count == 0) return 0;
        return s.Audio.Codec switch
        {
            AudioCodec.Copy => (int)(tracks.Sum(a => a.BitRate > 0 ? a.BitRate : 192_000) / 1000),
            AudioCodec.Flac or AudioCodec.Alac => tracks.Sum(a => (a.SampleRate > 0 ? a.SampleRate : 48000) * Math.Max(1, a.Channels) * 16 / 2 / 1000),
            AudioCodec.Pcm => tracks.Sum(a => (a.SampleRate > 0 ? a.SampleRate : 48000) * Math.Max(1, a.Channels) * 16 / 1000),
            _ => s.Audio.BitrateKbps * tracks.Count
        };
    }

    /// <summary>Hedef boyuta sığmak için gereken video bit hızı (kbps). 1 MB = 1 048 576 bayt.</summary>
    public static int VideoKbps(double targetMb, TimeSpan duration, int audioKbps)
    {
        var bits = targetMb * 1024 * 1024 * 8 * (1 - ContainerOverhead);
        var totalKbps = bits / 1000 / Math.Max(0.1, duration.TotalSeconds);
        return Math.Max(16, (int)Math.Floor(totalKbps) - audioKbps);
    }

    /// <summary>
    /// Hedef boyut bir üst sınırdır. Kısa videoda hesaplanan bit hızı anlamsız derecede yüksek çıkabilir
    /// (ör. 4 sn için 19 Mbps); bu hem dosyayı boşuna şişirir hem de bazı x264 sürümlerinde ikinci geçişi
    /// çökertir. Bu yüzden piksel başına 0,4 bit ile sınırlanır.
    /// </summary>
    public static int VideoKbps(EncodeSettings s, MediaInfo media)
    {
        var kbps = VideoKbps(s.Video.TargetSizeMb, EffectiveDuration(s, media), AudioKbpsTotal(s, media));
        return Math.Min(kbps, MaxUsefulKbps(s, media));
    }

    public static int MaxUsefulKbps(EncodeSettings s, MediaInfo media)
    {
        var v = media.PrimaryVideo;
        if (v is null) return int.MaxValue;
        var geo = PictureGeometry.Compute(s, v);
        var fps = Math.Min(v.FrameRate > 0 ? v.FrameRate : 30, s.Picture.MaxFps ?? double.MaxValue);
        return Math.Max(500, (int)((double)geo.Width * geo.Height * fps * 0.4 / 1000));
    }

    /// <summary>
    /// Çıktı boyutu tahmini (bayt). Sabit kalitede kesin hesap yoktur; piksel başına bit modeliyle
    /// kabaca tahmin edilir: H.264 için CRF 23'te ≈0,08 bpp, her +6 CRF yarıya iner.
    /// </summary>
    public static long EstimateBytes(EncodeSettings s, MediaInfo media)
    {
        var dur = EffectiveDuration(s, media).TotalSeconds;
        var audioBits = AudioKbpsTotal(s, media) * 1000.0 * dur;
        var v = media.PrimaryVideo;

        double videoBits;
        if (s.Video.Codec == VideoCodec.None || v is null) videoBits = 0;
        else if (s.Video.Codec == VideoCodec.Copy)
            videoBits = Math.Max(0, media.SizeBytes * 8.0 * (dur / Math.Max(0.1, media.Duration.TotalSeconds)) - AudioKbpsTotal(s, media) * 1000.0 * dur);
        else if (s.Video.RateControl == RateControl.TargetSize)
            return (long)(s.Video.TargetSizeMb * 1024 * 1024);
        else if (s.Video.RateControl == RateControl.AverageBitrate)
            videoBits = s.Video.BitrateKbps * 1000.0 * dur;
        else
        {
            var geo = PictureGeometry.Compute(s, v);
            double w = geo.Width, h = geo.Height;
            var fps = Math.Min(v.FrameRate > 0 ? v.FrameRate : 30, s.Picture.MaxFps ?? double.MaxValue);
            var pixelsPerSec = w * h * fps;

            double bpp = s.Video.Codec switch
            {
                VideoCodec.ProRes => s.Video.ProResProfile switch
                {
                    ProResProfile.Proxy => 0.75, ProResProfile.Lt => 1.7, ProResProfile.Standard => 2.4,
                    ProResProfile.Hq => 3.6, _ => 5.4
                },
                VideoCodec.Ffv1 => 6.0,
                // 1080p 29,97 fps'te LB 45, SQ 145, HQ/HQX 220, 444 440 Mbps
                VideoCodec.DnxHr => s.Video.DnxHrProfile switch
                {
                    DnxHrProfile.Lb => 0.72, DnxHrProfile.Sq => 2.33, DnxHrProfile.FourFourFour => 7.1, _ => 3.54
                },
                // 256 renk + LZW: hareketli içerikte piksel başına kabaca 1 bit
                VideoCodec.Gif => s.Video.GifQuality == GifQuality.Small ? 0.6 : 1.0,
                _ => 0.08 * Math.Pow(2, (23 - s.Video.Quality) / 6.0) * s.Video.Codec switch
                {
                    VideoCodec.Hevc => 0.6,
                    VideoCodec.Av1 => 0.5,
                    VideoCodec.Vp9 => 0.6,
                    _ => 1.0
                }
            };
            // Yüksek çözünürlükte piksel başına daha az bit gerekir
            if (s.Video.Codec is not (VideoCodec.ProRes or VideoCodec.Ffv1 or VideoCodec.DnxHr or VideoCodec.Gif))
                bpp *= Math.Pow(1920.0 * 1080 / Math.Max(1, w * h), 0.25);
            videoBits = pixelsPerSec * bpp * dur;
        }

        return (long)((videoBits + audioBits) / 8 * (1 + ContainerOverhead));
    }
}
