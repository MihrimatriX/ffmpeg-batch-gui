using FFmpegBatchGui.Core.Models;
using FFmpegBatchGui.Core.Presets;
using FFmpegBatchGui.Core.Transcoding;

namespace FFmpegBatchGui.Core.Tests;

public class ArgumentBuilderTests
{
    private static readonly EncoderCatalog Gpu = new(["libx264", "libx265", "libsvtav1", "libvpx-vp9", "prores_ks", "h264_nvenc", "hevc_nvenc", "av1_nvenc"]);

    private static List<string> Build(MediaInfo m, EncodeSettings settings, EncoderCatalog? cat = null, int pass = 0, LoudnormMeasurement? loud = null, string output = "out.mp4")
    {
        var s = SettingsNormalizer.Normalize(settings, m).Settings;
        return ArgumentBuilder.Build(new BuildRequest
        {
            Media = m,
            Settings = s,
            Encoder = (cat ?? Gpu).Resolve(s.Video.Codec, s.Video.Backend),
            OutputPath = output,
            Pass = pass,
            PassLogFile = pass > 0 ? "log" : null,
            Loudness = loud
        });
    }

    [Fact]
    public void Youtube_av1_preset_on_nvenc_keeps_hdr_and_maps_all_audio()
    {
        var s = BuiltInPresets.All.First(p => p.Id == "youtube-4k-av1").Settings;
        var a = TestData.Join(Build(TestData.Hdr(), s));

        Assert.StartsWith("-hwaccel cuda -i kaynak.mkv", a);
        Assert.Contains("-map 0:0 -map 0:1 -map 0:2", a);
        Assert.Contains("-c:v av1_nvenc -preset p5 -tune hq -rc vbr -cq 28 -b:v 0", a);
        Assert.Contains("-g 120", a);                 // 2 sn × 59,94 fps
        Assert.Contains("-pix_fmt p010le", a);
        Assert.Contains("-color_trc smpte2084", a);
        Assert.Contains("-c:a libopus -b:a 192k", a);
        Assert.Contains("aformat=channel_layouts=", a); // 5.1(side) Opus'a uygun düzene
        Assert.Contains("-movflags +faststart", a);
        Assert.EndsWith("out.mp4", a);
        // PGS MP4'e yazılamaz; yalnızca metin altyazı mov_text olarak
        Assert.Contains("-map 0:4", a);
        Assert.DoesNotContain("-map 0:3", a);
        Assert.Contains("-c:s mov_text", a);
    }

    [Fact]
    public void Discord_target_size_two_pass_first_pass_goes_to_null()
    {
        var s = BuiltInPresets.All.First(p => p.Id == "discord-10mb").Settings;
        var m = TestData.Sdr();
        var pass1 = TestData.Join(Build(m, s, pass: 1));
        var pass2 = TestData.Join(Build(m, s, pass: 2));

        var kbps = TargetSizeCalculator.VideoKbps(SettingsNormalizer.Normalize(s, m).Settings, m);
        Assert.Contains($"-c:v libx264 -preset slow -b:v {kbps}k -pass 1 -passlogfile log", pass1);
        Assert.Contains("-an", pass1);
        Assert.Contains("-f null", pass1);
        Assert.Contains("-vf scale=-2:720:flags=lanczos", pass2);
        Assert.Contains("-pass 2", pass2);
        Assert.Contains("-ac 2", pass2);
        Assert.DoesNotContain("-maxrate", pass2);
    }

    [Fact]
    public void Hevc_in_mp4_gets_hvc1_tag()
    {
        var s = new EncodeSettings { Container = Container.Mp4 };
        s.Video.Codec = VideoCodec.Hevc;
        s.Video.Backend = EncoderBackend.Cpu;
        var a = TestData.Join(Build(TestData.Sdr(), s));
        Assert.Contains("-c:v libx265 -preset medium -crf 23", a);
        Assert.Contains("-tag:v hvc1", a);
        Assert.DoesNotContain("-hwaccel", a);
    }

    [Fact]
    public void WebM_forces_vp9_and_opus()
    {
        var s = new EncodeSettings { Container = Container.WebM };
        s.Video.Codec = VideoCodec.H264;
        s.Audio.Codec = AudioCodec.Aac;
        var r = SettingsNormalizer.Normalize(s, TestData.Sdr());
        Assert.Equal(VideoCodec.Vp9, r.Settings.Video.Codec);
        Assert.Equal(AudioCodec.Opus, r.Settings.Audio.Codec);
        Assert.Equal(2, r.Warnings.Count);
    }

    [Fact]
    public void Two_pass_loudnorm_uses_measurements_and_pins_sample_rate()
    {
        var s = new EncodeSettings();
        s.Audio.Normalize = true;
        var loud = new LoudnormMeasurement(-23.5, -4.2, 6.1, -34, 0.02);
        var a = TestData.Join(Build(TestData.Sdr(), s, loud: loud));
        Assert.Contains("loudnorm=I=-14:TP=-1.5:LRA=11:measured_I=-23.5:measured_TP=-4.2:measured_LRA=6.1:measured_thresh=-34:offset=0.02:linear=true", a);
        Assert.Contains("-ar 44100", a);
    }

    [Fact]
    public void Tone_mapping_adds_zscale_chain_and_bt709_tags()
    {
        var s = new EncodeSettings();
        s.Video.Codec = VideoCodec.H264;
        s.Color.ToneMapToSdr = true;
        var a = TestData.Join(Build(TestData.Hdr(), s));
        Assert.Contains("tonemap=tonemap=hable", a);
        Assert.Contains("-color_primaries bt709", a);
        Assert.Contains("-pix_fmt yuv420p", a);
    }

    [Fact]
    public void Remux_copies_streams_without_filters()
    {
        var s = BuiltInPresets.All.First(p => p.Id == "remux-mp4").Settings;
        var a = TestData.Join(Build(TestData.Sdr(), s));
        Assert.Contains("-c:v copy", a);
        Assert.Contains("-c:a copy", a);
        Assert.DoesNotContain("-vf", a);
        Assert.DoesNotContain("-hwaccel", a);
    }

    [Fact]
    public void Audio_extraction_drops_video()
    {
        var s = BuiltInPresets.All.First(p => p.Id == "audio-mp3").Settings;
        var a = Build(TestData.Sdr(), s, output: "out.mp3");
        Assert.Contains("-vn", a);
        Assert.Contains("libmp3lame", a);
        Assert.DoesNotContain("-c:v", a);
    }

    [Fact]
    public void ProRes_goes_to_mov_and_uses_10bit_422()
    {
        var s = new EncodeSettings { Container = Container.Mp4 };
        s.Video.Codec = VideoCodec.ProRes;
        var r = SettingsNormalizer.Normalize(s, TestData.Sdr());
        Assert.Equal(Container.Mov, r.Settings.Container);
        var a = TestData.Join(Build(TestData.Sdr(), s, output: "out.mov"));
        Assert.Contains("-c:v prores_ks -profile:v 3 -vendor apl0", a);
        Assert.Contains("-pix_fmt yuv422p10le", a);
    }

    [Fact]
    public void Trim_uses_fast_seek_and_duration()
    {
        var s = new EncodeSettings { TrimStart = 10, TrimEnd = 40 };
        var a = TestData.Join(Build(TestData.Sdr(), s));
        Assert.Contains("-ss 10 -i oyun.mp4 -t 30", a);
    }

    [Fact]
    public void Filter_path_escapes_windows_drive_colon() =>
        Assert.Equal(@"'C\:/Videolar/Altyazı.srt'", ArgumentBuilder.FilterPath(@"C:\Videolar\Altyazı.srt"));
}

public class TargetSizeTests
{
    [Fact]
    public void Ten_mb_over_22_minutes_leaves_small_video_bitrate()
    {
        var kbps = TargetSizeCalculator.VideoKbps(10, TimeSpan.FromSeconds(1335), 64);
        Assert.InRange(kbps, 16, 20);
    }

    [Fact]
    public void Warns_when_target_is_too_small()
    {
        var s = BuiltInPresets.All.First(p => p.Id == "discord-10mb").Settings;
        var r = SettingsNormalizer.Normalize(s, TestData.Sdr());
        Assert.Contains(r.Warnings, w => w.Contains("Hedef boyut"));
    }

    [Fact]
    public void Estimate_is_in_a_sane_range_for_1080p_h264()
    {
        var s = new EncodeSettings();
        s.Video.Quality = 23;
        var bytes = TargetSizeCalculator.EstimateBytes(s, TestData.Sdr());
        var mbps = bytes * 8.0 / 1335 / 1_000_000;
        Assert.InRange(mbps, 3, 8);
    }
}
