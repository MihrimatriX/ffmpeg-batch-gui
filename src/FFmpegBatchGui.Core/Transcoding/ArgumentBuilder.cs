using System.Globalization;
using FFmpegBatchGui.Core.Models;

namespace FFmpegBatchGui.Core.Transcoding;

public sealed record BuildRequest
{
    public required MediaInfo Media { get; init; }
    /// <summary><see cref="SettingsNormalizer"/>'dan geçmiş ayarlar.</summary>
    public required EncodeSettings Settings { get; init; }
    public required ResolvedEncoder? Encoder { get; init; }
    public required string OutputPath { get; init; }
    /// <summary>0 = tek geçiş, 1 = analiz geçişi, 2 = ikinci geçiş.</summary>
    public int Pass { get; init; }
    public string? PassLogFile { get; init; }
    public CropRect? Crop { get; init; }
    public LoudnormMeasurement? Loudness { get; init; }
    public string? SidecarSubtitle { get; init; }
}

/// <summary>
/// Ayarları ffmpeg argüman listesine çevirir. Asla string birleştirip kabuğa vermez:
/// liste doğrudan <see cref="System.Diagnostics.ProcessStartInfo.ArgumentList"/>'e gider,
/// böylece boşluklu ve Türkçe karakterli yollar tırnak sorunu yaşatmaz.
/// </summary>
public static class ArgumentBuilder
{
    public static string NullDevice => OperatingSystem.IsWindows() ? "NUL" : "/dev/null";

    public static List<string> Build(BuildRequest r)
    {
        var s = r.Settings;
        var m = r.Media;
        var enc = r.Encoder;
        var v = m.PrimaryVideo;
        var hasVideoOut = enc is not null && v is not null && s.Video.Codec != VideoCodec.None;
        var isCopy = enc?.Name == "copy";
        var firstPass = r.Pass == 1;
        var a = new List<string>();

        // ---- Giriş ----
        if (hasVideoOut && !isCopy && s.Video.HardwareDecode && enc!.Backend == EncoderBackend.Nvenc)
            a.AddRange(["-hwaccel", "cuda"]);
        else if (hasVideoOut && !isCopy && s.Video.HardwareDecode && enc!.IsHardware)
            a.AddRange(["-hwaccel", "auto"]);

        a.AddRange(ArgSplitter.Split(s.Custom.InputArgs));
        if (s.TrimStart is > 0) a.AddRange(["-ss", F(s.TrimStart.Value)]);
        a.AddRange(["-i", m.Path]);

        var sidecar = !firstPass && s.Subtitles.Mode == SubtitleMode.Keep && r.SidecarSubtitle is not null ? r.SidecarSubtitle : null;
        if (sidecar is not null) a.AddRange(["-i", sidecar]);

        if (s.TrimEnd is > 0)
            a.AddRange(["-t", F(Math.Max(0.1, s.TrimEnd.Value - (s.TrimStart ?? 0)))]);

        // ---- Akış eşleme ----
        if (hasVideoOut) a.AddRange(["-map", $"0:{v!.Index}"]);

        List<AudioStreamInfo> audioTracks = s.Audio.Codec == AudioCodec.None || firstPass
            ? []
            : s.Audio.Tracks == AudioTrackSelection.All ? m.Audio.ToList() : m.Audio.Take(1).ToList();
        foreach (var t in audioTracks) a.AddRange(["-map", $"0:{t.Index}"]);

        List<SubtitleStreamInfo> subtitleMaps = firstPass ? [] : SubtitlePlan(s, m);
        foreach (var sub in subtitleMaps) a.AddRange(["-map", $"0:{sub.Index}"]);
        if (sidecar is not null && SubtitleCodecFor(s.Container, m) is not null) a.AddRange(["-map", "1:0"]);

        // ---- Video ----
        if (!hasVideoOut) a.Add("-vn");
        else if (isCopy) a.AddRange(["-c:v", "copy"]);
        else
        {
            var filters = VideoFilters(r);
            if (filters.Count > 0) a.AddRange(["-vf", string.Join(",", filters)]);
            a.AddRange(VideoCodecArgs(r));
        }

        // ---- Ses ----
        if (audioTracks.Count == 0) a.Add("-an");
        else
        {
            a.AddRange(AudioCodecArgs(s));
            var af = AudioFilters(r, audioTracks);
            if (af.Count > 0) a.AddRange(["-af", string.Join(",", af)]);
            if (s.Audio.Channels is int ch) a.AddRange(["-ac", ch.ToString(CultureInfo.InvariantCulture)]);
            // loudnorm içeride 192 kHz'e çıkarır; örnekleme hızını sabitlemek şart.
            int? rate = s.Audio.SampleRate;
            if (rate is null && s.Audio.Normalize)
                rate = audioTracks[0].SampleRate is >= 44100 and <= 48000 ? audioTracks[0].SampleRate : 48000;
            if (rate is int ar && s.Audio.Codec != AudioCodec.Copy) a.AddRange(["-ar", ar.ToString(CultureInfo.InvariantCulture)]);
        }

        // ---- Altyazı ----
        if (firstPass || s.Subtitles.Mode != SubtitleMode.Keep || (subtitleMaps.Count == 0 && sidecar is null)) a.Add("-sn");
        else if (SubtitleCodecFor(s.Container, m) is string sc) a.AddRange(["-c:s", sc]);

        // ---- Meta veri ----
        if (!firstPass)
        {
            a.AddRange(["-map_metadata", s.Metadata.KeepMetadata ? "0" : "-1"]);
            a.AddRange(["-map_chapters", s.Metadata.KeepChapters ? "0" : "-1"]);
            if (s.Metadata.FastStart && s.Container is Container.Mp4 or Container.Mov or Container.M4a)
                a.AddRange(["-movflags", "+faststart"]);
        }

        a.AddRange(ArgSplitter.Split(s.Custom.OutputArgs));

        if (firstPass) a.AddRange(["-f", "null", NullDevice]);
        else a.Add(r.OutputPath);
        return a;
    }

    // ------------------------------------------------------------------ video

    private static List<string> VideoFilters(BuildRequest r)
    {
        var s = r.Settings;
        var v = r.Media.PrimaryVideo!;
        var f = new List<string>();

        switch (s.Picture.Deinterlace)
        {
            case DeinterlaceMode.Auto when v.IsInterlaced:
                f.Add("bwdif=mode=send_frame:deint=interlaced"); break;
            case DeinterlaceMode.Always:
                f.Add("bwdif=mode=send_frame"); break;
        }

        if (r.Crop is not null) f.Add(r.Crop.Filter);

        var height = r.Crop?.Height ?? v.Height;
        if (s.Picture.MaxHeight is int maxH && height > maxH)
            f.Add($"scale=-2:{maxH}:flags={s.Picture.Scaler}");

        if (s.Picture.MaxFps is double maxFps && v.FrameRate > maxFps + 0.01)
            f.Add($"fps={F(maxFps)}");

        if (s.Color.ToneMapToSdr && v.IsHdr)
            f.Add($"zscale=t=linear:npl=100,format=gbrpf32le,zscale=p=bt709,tonemap=tonemap={s.Color.ToneMapAlgorithm}:desat=0,zscale=t=bt709:m=bt709:r=tv");

        switch (s.Picture.Denoise)
        {
            case DenoiseLevel.Light: f.Add("hqdn3d=1.5:1.5:6:6"); break;
            case DenoiseLevel.Medium: f.Add("hqdn3d=3:3:9:9"); break;
            case DenoiseLevel.Strong: f.Add("nlmeans=s=4"); break;
        }

        switch (s.Picture.Rotate)
        {
            case 90: f.Add("transpose=1"); break;
            case 180: f.Add("hflip,vflip"); break;
            case 270: f.Add("transpose=2"); break;
        }

        if (!string.IsNullOrWhiteSpace(s.Custom.ExtraVideoFilter)) f.Add(s.Custom.ExtraVideoFilter.Trim());

        if (s.Subtitles.Mode == SubtitleMode.BurnIn && r.Pass != 1)
        {
            if (r.SidecarSubtitle is not null)
                f.Add($"subtitles={FilterPath(r.SidecarSubtitle)}");
            else if (r.Media.Subtitles.FirstOrDefault(x => x.IsText) is not null)
            {
                var textIndex = r.Media.Subtitles.TakeWhile(x => !x.IsText).Count();
                f.Add($"subtitles={FilterPath(r.Media.Path)}:si={textIndex}");
            }
        }
        return f;
    }

    private static IEnumerable<string> VideoCodecArgs(BuildRequest r)
    {
        var s = r.Settings;
        var vs = s.Video;
        var enc = r.Encoder!;
        var v = r.Media.PrimaryVideo!;
        var a = new List<string> { "-c:v", enc.Name };
        var name = enc.Name;

        var bitrateKbps = vs.RateControl switch
        {
            RateControl.AverageBitrate => vs.BitrateKbps,
            RateControl.TargetSize => TargetSizeCalculator.VideoKbps(s, r.Media),
            _ => 0
        };
        var usesBitrate = bitrateKbps > 0;
        var q = vs.Quality.ToString(CultureInfo.InvariantCulture);

        switch (enc.Backend)
        {
            case EncoderBackend.Nvenc:
                a.AddRange(["-preset", vs.Speed switch { SpeedPreset.Fast => "p3", SpeedPreset.Slow => "p7", _ => "p5" }]);
                a.AddRange(["-tune", string.IsNullOrWhiteSpace(vs.Tune) ? "hq" : vs.Tune]);
                if (usesBitrate)
                    a.AddRange(["-rc", "vbr", "-b:v", K(bitrateKbps), "-maxrate", K(bitrateKbps * 3 / 2), "-bufsize", K(bitrateKbps * 2), "-multipass", "fullres"]);
                else
                    a.AddRange(["-rc", "vbr", "-cq", q, "-b:v", "0"]);
                if (vs.Lookahead is int la) a.AddRange(["-rc-lookahead", la.ToString(CultureInfo.InvariantCulture)]);
                if (vs.AdaptiveQuantization)
                {
                    a.AddRange(["-spatial-aq", "1"]);
                    if (name != "av1_nvenc") a.AddRange(["-temporal-aq", "1"]);
                }
                break;

            case EncoderBackend.Qsv:
                a.AddRange(["-preset", vs.Speed switch { SpeedPreset.Fast => "veryfast", SpeedPreset.Slow => "veryslow", _ => "medium" }]);
                if (usesBitrate) a.AddRange(["-b:v", K(bitrateKbps), "-maxrate", K(bitrateKbps * 3 / 2)]);
                else a.AddRange(["-global_quality", q]);
                if (vs.Lookahead is int qla) a.AddRange(["-look_ahead_depth", qla.ToString(CultureInfo.InvariantCulture)]);
                break;

            case EncoderBackend.Amf:
                a.AddRange(["-quality", vs.Speed switch { SpeedPreset.Fast => "speed", SpeedPreset.Slow => "quality", _ => "balanced" }]);
                if (usesBitrate) a.AddRange(["-rc", "vbr_peak", "-b:v", K(bitrateKbps), "-maxrate", K(bitrateKbps * 3 / 2)]);
                else
                {
                    a.AddRange(["-rc", "cqp", "-qp_i", q, "-qp_p", q]);
                    if (name != "av1_amf") a.AddRange(["-qp_b", q]);
                }
                break;

            default:
                switch (name)
                {
                    case "libx264":
                    case "libx265":
                        a.AddRange(["-preset", vs.Speed switch { SpeedPreset.Fast => "veryfast", SpeedPreset.Slow => "slow", _ => "medium" }]);
                        if (usesBitrate)
                        {
                            a.AddRange(["-b:v", K(bitrateKbps)]);
                            if (r.Pass == 0) a.AddRange(["-maxrate", K(bitrateKbps * 3 / 2), "-bufsize", K(bitrateKbps * 2)]);
                        }
                        else a.AddRange(["-crf", q]);
                        if (!string.IsNullOrWhiteSpace(vs.Tune)) a.AddRange(["-tune", vs.Tune]);
                        if (r.Pass > 0 && r.PassLogFile is not null)
                        {
                            if (name == "libx264") a.AddRange(["-pass", r.Pass.ToString(CultureInfo.InvariantCulture), "-passlogfile", r.PassLogFile]);
                            else a.AddRange(["-x265-params", $"pass={r.Pass}:stats={X265Path(r.PassLogFile)}"]);
                        }
                        break;

                    case "libsvtav1":
                        a.AddRange(["-preset", vs.Speed switch { SpeedPreset.Fast => "10", SpeedPreset.Slow => "4", _ => "7" }]);
                        if (usesBitrate) a.AddRange(["-b:v", K(bitrateKbps)]);
                        else a.AddRange(["-crf", q]);
                        break;

                    case "libvpx-vp9":
                        a.AddRange(["-deadline", "good", "-cpu-used", vs.Speed switch { SpeedPreset.Fast => "4", SpeedPreset.Slow => "1", _ => "2" }, "-row-mt", "1"]);
                        if (usesBitrate) a.AddRange(["-b:v", K(bitrateKbps)]);
                        else a.AddRange(["-crf", q, "-b:v", "0"]);
                        if (r.Pass > 0 && r.PassLogFile is not null)
                            a.AddRange(["-pass", r.Pass.ToString(CultureInfo.InvariantCulture), "-passlogfile", r.PassLogFile]);
                        break;

                    case "prores_ks":
                        a.AddRange(["-profile:v", ((int)vs.ProResProfile).ToString(CultureInfo.InvariantCulture), "-vendor", "apl0"]);
                        break;

                    case "ffv1":
                        a.AddRange(["-level", "3", "-g", "1", "-slices", "16", "-slicecrc", "1"]);
                        break;
                }
                break;
        }

        // Ortak ayarlar
        var gopApplies = name is not ("prores_ks" or "ffv1");
        if (gopApplies && vs.KeyframeSeconds is double ks && ks > 0)
        {
            var fps = Math.Min(v.FrameRate > 0 ? v.FrameRate : 30, s.Picture.MaxFps ?? double.MaxValue);
            a.AddRange(["-g", Math.Max(1, (int)Math.Round(ks * fps)).ToString(CultureInfo.InvariantCulture)]);
        }
        if (vs.BFrames is int bf && name is not ("prores_ks" or "ffv1" or "libvpx-vp9" or "libsvtav1"))
            a.AddRange(["-bf", bf.ToString(CultureInfo.InvariantCulture)]);
        if (!string.IsNullOrWhiteSpace(vs.Profile) && name is not ("prores_ks" or "ffv1"))
            a.AddRange(["-profile:v", vs.Profile]);

        if (PixelFormat(r) is string pf) a.AddRange(["-pix_fmt", pf]);
        a.AddRange(ColorArgs(r));

        // Apple cihazlar HEVC'yi yalnızca hvc1 etiketiyle oynatır
        if (enc.Codec == VideoCodec.Hevc && s.Container is Container.Mp4 or Container.Mov)
            a.AddRange(["-tag:v", "hvc1"]);
        return a;
    }

    private static string? PixelFormat(BuildRequest r)
    {
        var s = r.Settings;
        var enc = r.Encoder!;
        return enc.Name switch
        {
            "prores_ks" => s.Video.ProResProfile == ProResProfile.FourFourFourFour ? "yuva444p10le" : "yuv422p10le",
            "ffv1" => null,
            _ when s.Video.TenBit && !s.Color.ToneMapToSdr => enc.IsHardware ? "p010le" : "yuv420p10le",
            _ => enc.IsHardware && enc.Backend != EncoderBackend.Nvenc ? "nv12" : "yuv420p"
        };
    }

    private static IEnumerable<string> ColorArgs(BuildRequest r)
    {
        var v = r.Media.PrimaryVideo!;
        var s = r.Settings;
        if (s.Color.ToneMapToSdr && v.IsHdr)
            return ["-color_primaries", "bt709", "-color_trc", "bt709", "-colorspace", "bt709"];
        if (v.IsHdr && s.Color.KeepHdr && s.Video.TenBit)
            return ["-color_primaries", v.ColorPrimaries ?? "bt2020", "-color_trc", v.ColorTransfer ?? "smpte2084", "-colorspace", v.ColorSpace ?? "bt2020nc"];
        return [];
    }

    // ------------------------------------------------------------------ ses

    private static IEnumerable<string> AudioCodecArgs(EncodeSettings s)
    {
        var br = K(s.Audio.BitrateKbps);
        return s.Audio.Codec switch
        {
            AudioCodec.Copy => ["-c:a", "copy"],
            AudioCodec.Aac => ["-c:a", "aac", "-b:a", br],
            AudioCodec.Opus => ["-c:a", "libopus", "-b:a", br],
            AudioCodec.Mp3 => ["-c:a", "libmp3lame", "-b:a", br],
            AudioCodec.Flac => ["-c:a", "flac"],
            AudioCodec.Pcm => ["-c:a", "pcm_s16le"],
            _ => []
        };
    }

    private static List<string> AudioFilters(BuildRequest r, List<AudioStreamInfo> tracks)
    {
        var s = r.Settings;
        var f = new List<string>();
        if (s.Audio.Codec == AudioCodec.Copy) return f;

        // libopus "5.1(side)" düzenini kabul etmez; standart düzene çevrilir.
        if (s.Audio.Codec == AudioCodec.Opus && s.Audio.Channels is null && tracks.Any(t => t.Channels > 2))
            f.Add("aformat=channel_layouts=7.1|5.1|stereo|mono");

        if (s.Audio.Normalize)
        {
            var i = F(s.Audio.TargetLufs);
            var tp = F(s.Audio.TruePeak);
            f.Add(r.Loudness is { } l
                ? $"loudnorm=I={i}:TP={tp}:LRA=11:measured_I={F(l.InputI)}:measured_TP={F(l.InputTp)}:measured_LRA={F(l.InputLra)}:measured_thresh={F(l.InputThresh)}:offset={F(l.TargetOffset)}:linear=true"
                : $"loudnorm=I={i}:TP={tp}:LRA=11");
        }
        return f;
    }

    // ------------------------------------------------------------------ altyazı

    private static List<SubtitleStreamInfo> SubtitlePlan(EncodeSettings s, MediaInfo m)
    {
        if (s.Subtitles.Mode != SubtitleMode.Keep) return [];
        return s.Container switch
        {
            Container.Mkv => m.Subtitles.ToList(),
            Container.Mp4 or Container.Mov or Container.WebM => m.Subtitles.Where(x => x.IsText).ToList(),
            _ => []
        };
    }

    private static string? SubtitleCodecFor(Container c, MediaInfo m) => c switch
    {
        // MKV mov_text taşıyamaz; MP4 kaynaklı metin altyazılar SRT'ye çevrilir.
        Container.Mkv => m.Subtitles.Any(x => x.Codec == "mov_text") ? "srt" : "copy",
        Container.Mp4 or Container.Mov => "mov_text",
        Container.WebM => "webvtt",
        _ => null
    };

    // ------------------------------------------------------------------ yardımcılar

    /// <summary>Filtre grafiği içinde Windows yolu: ters eğik çizgi → /, iki nokta ve tırnak kaçışlı.</summary>
    public static string FilterPath(string path) =>
        "'" + path.Replace("\\", "/").Replace(":", "\\:").Replace("'", "\\'") + "'";

    private static string X265Path(string path) => path.Replace("\\", "/").Replace(":", "\\:");

    private static string K(int kbps) => kbps.ToString(CultureInfo.InvariantCulture) + "k";
    private static string F(double d) => d.ToString("0.###", CultureInfo.InvariantCulture);
}
