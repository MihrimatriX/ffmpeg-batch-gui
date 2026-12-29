using FFmpegBatchGui.Core.Models;
using FFmpegBatchGui.Core.Presets;
using FFmpegBatchGui.Core.Probing;
using FFmpegBatchGui.Core.Transcoding;

namespace FFmpegBatchGui.Core.Tests;

public class ArgumentBuilderTests
{
    private static readonly EncoderCatalog Gpu = new(["libx264", "libx265", "libsvtav1", "libvpx-vp9", "prores_ks", "h264_nvenc", "hevc_nvenc", "av1_nvenc"]);

    private static List<string> Build(MediaInfo m, EncodeSettings settings, EncoderCatalog? cat = null, int pass = 0, LoudnormMeasurement? loud = null, string output = "out.mp4", string? sidecar = null)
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
            Loudness = loud,
            SidecarSubtitle = sidecar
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
        Assert.Contains($"-c:v libx264 -preset slow -b:v {kbps}k -pass:v 1 -passlogfile:v log", pass1);
        Assert.Contains("-an", pass1);
        Assert.Contains("-f null", pass1);
        Assert.Contains("-vf scale=-2:720:flags=lanczos", pass2);
        Assert.Contains("-pass:v 2", pass2);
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

    [Fact]
    public void Filter_path_escapes_apostrophe_for_both_parser_levels() =>
        Assert.Equal(@"'D\:/Ali\'\''nin Videosu.srt'", ArgumentBuilder.FilterPath(@"D:\Ali'nin Videosu.srt"));

    // ---------------------------------------------------------------- codec'e göre geçerli seçenekler

    [Theory]
    [InlineData("libx264", "film", "film")]
    [InlineData("libx264", "hq", null)]          // NVENC'e özgü
    [InlineData("libx265", "film", null)]        // x265'te "film" yok
    [InlineData("libx265", "grain", "grain")]
    [InlineData("hevc_nvenc", "film", null)]
    [InlineData("hevc_nvenc", "ll", "ll")]
    [InlineData("libsvtav1", "grain", null)]
    [InlineData("libx264", "  ", null)]
    public void Tune_is_only_passed_to_encoders_that_know_it(string encoder, string tune, string? expected) =>
        Assert.Equal(expected, ArgumentBuilder.TuneFor(encoder, tune));

    [Fact]
    public void X264_tune_does_not_leak_into_nvenc_or_x265()
    {
        var s = new EncodeSettings();
        s.Video.Codec = VideoCodec.Hevc;
        s.Video.Tune = "film";

        var nvenc = TestData.Join(Build(TestData.Sdr(), s));
        Assert.Contains("-c:v hevc_nvenc -preset p5 -tune hq", nvenc);

        s.Video.Backend = EncoderBackend.Cpu;
        Assert.DoesNotContain("-tune", TestData.Join(Build(TestData.Sdr(), s)));
    }

    [Fact]
    public void H264_drops_ten_bit_and_foreign_profile_with_warnings()
    {
        var s = new EncodeSettings();
        s.Video.Codec = VideoCodec.H264;
        s.Video.TenBit = true;
        s.Video.Profile = "main10";

        var r = SettingsNormalizer.Normalize(s, TestData.Sdr());
        Assert.False(r.Settings.Video.TenBit);
        Assert.Null(r.Settings.Video.Profile);
        Assert.Equal(2, r.Warnings.Count);

        var a = TestData.Join(Build(TestData.Sdr(), s));
        Assert.Contains("-pix_fmt yuv420p", a);
        Assert.DoesNotContain("-profile:v", a);
        Assert.DoesNotContain("p010le", a);
    }

    [Fact]
    public void Hevc_main10_profile_turns_on_ten_bit_and_main_is_dropped_for_ten_bit()
    {
        var s = new EncodeSettings();
        s.Video.Codec = VideoCodec.Hevc;
        s.Video.Profile = "main10";
        Assert.True(SettingsNormalizer.Normalize(s, TestData.Sdr()).Settings.Video.TenBit);

        s.Video.Profile = "main";
        s.Video.TenBit = true;
        Assert.Null(SettingsNormalizer.Normalize(s, TestData.Sdr()).Settings.Video.Profile);
    }

    [Fact]
    public void Profile_left_over_from_another_codec_is_not_sent_to_av1_or_vp9()
    {
        var s = new EncodeSettings { Container = Container.Mkv };
        s.Video.Codec = VideoCodec.Av1;
        s.Video.Backend = EncoderBackend.Cpu;
        s.Video.Profile = "high";
        Assert.DoesNotContain("-profile:v", TestData.Join(Build(TestData.Sdr(), s, output: "out.mkv")));
    }

    [Fact]
    public void X265_options_are_merged_into_a_single_params_argument()
    {
        var s = new EncodeSettings { Container = Container.Mkv };
        s.Video.Codec = VideoCodec.Hevc;
        s.Video.Backend = EncoderBackend.Cpu;
        s.Video.RateControl = RateControl.AverageBitrate;
        s.Video.Lookahead = 40;
        s.Video.AdaptiveQuantization = false;

        var a = Build(TestData.Sdr(), s, pass: 2, output: "out.mkv");
        Assert.Single(a, x => x == "-x265-params");
        Assert.Contains("pass=2:stats=log:rc-lookahead=40:aq-mode=0", a);
    }

    [Fact]
    public void X264_gets_lookahead_and_can_disable_adaptive_quantization()
    {
        var s = new EncodeSettings();
        s.Video.Backend = EncoderBackend.Cpu;
        s.Video.Lookahead = 60;
        s.Video.AdaptiveQuantization = false;
        var a = TestData.Join(Build(TestData.Sdr(), s));
        Assert.Contains("-rc-lookahead 60 -aq-mode 0", a);
    }

    // ---------------------------------------------------------------- kopyalama

    [Fact]
    public void Copying_hevc_into_mp4_keeps_the_apple_compatible_tag()
    {
        var s = BuiltInPresets.All.First(p => p.Id == "remux-mp4").Settings;
        var a = TestData.Join(Build(TestData.Hdr(), s));
        Assert.Contains("-c:v copy -tag:v hvc1", a);
    }

    [Fact]
    public void WebM_allows_copy_when_the_source_already_fits()
    {
        var media = FFprobeParser.Parse("klip.webm", """
        { "streams": [
            { "index": 0, "codec_name": "vp9", "codec_type": "video", "width": 1280, "height": 720, "pix_fmt": "yuv420p", "avg_frame_rate": "30/1" },
            { "index": 1, "codec_name": "opus", "codec_type": "audio", "channels": 2, "sample_rate": "48000" } ],
          "format": { "format_name": "matroska,webm", "duration": "60.0", "size": "1000000" } }
        """);
        var s = new EncodeSettings { Container = Container.WebM };
        s.Video.Codec = VideoCodec.Copy;
        s.Audio.Codec = AudioCodec.Copy;

        var r = SettingsNormalizer.Normalize(s, media);
        Assert.Empty(r.Warnings);
        Assert.Equal(VideoCodec.Copy, r.Settings.Video.Codec);
        Assert.Equal(AudioCodec.Copy, r.Settings.Audio.Codec);

        // H.264 kaynak WebM'e kopyalanamaz
        Assert.Equal(VideoCodec.Vp9, SettingsNormalizer.Normalize(s, TestData.Sdr()).Settings.Video.Codec);
    }

    // ---------------------------------------------------------------- altyazı

    private static MediaInfo MixedSubtitles() => FFprobeParser.Parse("film.mkv", """
    { "streams": [
        { "index": 0, "codec_name": "h264", "codec_type": "video", "width": 1920, "height": 1080, "pix_fmt": "yuv420p", "avg_frame_rate": "24/1" },
        { "index": 1, "codec_name": "aac", "codec_type": "audio", "channels": 2, "sample_rate": "48000" },
        { "index": 2, "codec_name": "hdmv_pgs_subtitle", "codec_type": "subtitle" },
        { "index": 3, "codec_name": "mov_text", "codec_type": "subtitle" },
        { "index": 4, "codec_name": "ass", "codec_type": "subtitle" },
        { "index": 5, "codec_name": "ttf", "codec_type": "attachment" } ],
      "format": { "format_name": "matroska,webm", "duration": "600.0", "size": "900000000" } }
    """);

    [Fact]
    public void Mkv_converts_only_mov_text_and_copies_the_other_subtitles_and_fonts()
    {
        var s = new EncodeSettings { Container = Container.Mkv };
        var a = TestData.Join(Build(MixedSubtitles(), s, EncoderCatalog.SoftwareOnly, output: "out.mkv"));
        Assert.Contains("-map 0:2 -map 0:3 -map 0:4 -map 0:t", a);
        Assert.Contains("-c:s copy -c:s:1 srt", a);   // PGS ve ASS kopya, mov_text → SRT
    }

    [Fact]
    public void Sidecar_subtitle_is_seeked_together_with_the_video()
    {
        var s = new EncodeSettings { Container = Container.Mkv, TrimStart = 90 };
        var a = TestData.Join(Build(TestData.Sdr(), s, EncoderCatalog.SoftwareOnly, output: "out.mkv", sidecar: "oyun.srt"));
        Assert.Contains("-ss 90 -i oyun.mp4 -ss 90 -i oyun.srt", a);
        Assert.Contains("-map 1:0", a);
        Assert.Contains("-c:s copy", a);
    }

    [Fact]
    public void Burned_in_subtitles_stay_in_sync_when_trimming()
    {
        var s = new EncodeSettings { TrimStart = 90 };
        s.Subtitles.Mode = SubtitleMode.BurnIn;
        var a = Build(TestData.Sdr(), s, EncoderCatalog.SoftwareOnly, sidecar: "oyun.srt");
        var vf = a[a.IndexOf("-vf") + 1];
        Assert.Equal("setpts=PTS+90/TB,subtitles='oyun.srt',setpts=PTS-90/TB", vf);
        Assert.DoesNotContain("oyun.srt", a.Where((_, i) => i > 0 && a[i - 1] == "-i"));
    }

    [Fact]
    public void Burn_in_warns_when_the_source_only_has_bitmap_subtitles()
    {
        var media = FFprobeParser.Parse("film.mkv", """
        { "streams": [
            { "index": 0, "codec_name": "h264", "codec_type": "video", "width": 1920, "height": 1080, "pix_fmt": "yuv420p", "avg_frame_rate": "24/1" },
            { "index": 1, "codec_name": "hdmv_pgs_subtitle", "codec_type": "subtitle" } ],
          "format": { "format_name": "matroska,webm", "duration": "600.0" } }
        """);
        var s = new EncodeSettings();
        s.Subtitles.Mode = SubtitleMode.BurnIn;
        Assert.Contains(SettingsNormalizer.Normalize(s, media).Warnings, w => w.Contains("resim tabanlı"));
    }

    // ---------------------------------------------------------------- kırpma ve kapak resmi

    [Fact]
    public void Trim_end_before_start_is_ignored_with_a_warning()
    {
        var s = new EncodeSettings { TrimStart = 40, TrimEnd = 10 };
        var r = SettingsNormalizer.Normalize(s, TestData.Sdr());
        Assert.Null(r.Settings.TrimEnd);
        Assert.Single(r.Warnings);
        Assert.DoesNotContain("-t", Build(TestData.Sdr(), s));
    }

    [Fact]
    public void Trim_start_past_the_end_disables_trimming()
    {
        var s = new EncodeSettings { TrimStart = 99999 };
        var r = SettingsNormalizer.Normalize(s, TestData.Sdr());
        Assert.Null(r.Settings.TrimStart);
        Assert.DoesNotContain("-ss", Build(TestData.Sdr(), s));
    }

    [Fact]
    public void Cover_art_in_an_audio_file_is_not_treated_as_video()
    {
        var media = FFprobeParser.Parse("sarki.mp3", """
        { "streams": [
            { "index": 0, "codec_name": "mp3", "codec_type": "audio", "channels": 2, "sample_rate": "44100", "bit_rate": "320000" },
            { "index": 1, "codec_name": "mjpeg", "codec_type": "video", "width": 600, "height": 600, "pix_fmt": "yuvj420p",
              "disposition": { "attached_pic": 1 } } ],
          "format": { "format_name": "mp3", "duration": "200.0", "size": "8000000" } }
        """);
        Assert.False(media.HasVideo);
        Assert.NotNull(media.CoverArt);
        Assert.Equal("MP3 ses", media.ShortDescription);

        var s = BuiltInPresets.All.First(p => p.Id == "youtube-1080-h264").Settings;
        var a = Build(media, s, EncoderCatalog.SoftwareOnly);
        Assert.Contains("-vn", a);
        Assert.DoesNotContain("-c:v", a);
    }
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
