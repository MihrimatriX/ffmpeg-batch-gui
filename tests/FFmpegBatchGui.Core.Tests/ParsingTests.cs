using FFmpegBatchGui.Core.Probing;
using FFmpegBatchGui.Core.Transcoding;

namespace FFmpegBatchGui.Core.Tests;

public class FFprobeParserTests
{
    [Fact]
    public void Parses_hdr_video_audio_and_subtitles()
    {
        var m = TestData.Hdr();
        Assert.Equal(TimeSpan.FromSeconds(252), m.Duration);
        Assert.Equal(3, m.ChapterCount);
        var v = Assert.Single(m.Video);
        Assert.Equal(3840, v.Width);
        Assert.Equal(10, v.BitDepth);
        Assert.True(v.IsHdr);
        Assert.Equal(59.94, v.FrameRate, 2);
        Assert.Equal("4K", v.ResolutionLabel);
        Assert.Equal(2, m.Audio.Count);
        Assert.Equal("tur", m.Audio[0].Language);
        Assert.False(m.Subtitles[0].IsText);
        Assert.True(m.Subtitles[1].IsText);
        Assert.Equal("HEVC 4K", m.ShortDescription);
    }

    [Theory]
    [InlineData("30000/1001", 29.97)]
    [InlineData("25/1", 25)]
    [InlineData("0/0", 0)]
    [InlineData("", 0)]
    public void Parses_frame_rates(string rate, double expected) =>
        Assert.Equal(expected, FFprobeParser.ParseRate(rate), 2);
}

public class ProgressParserTests
{
    [Fact]
    public void Emits_snapshot_only_at_block_end()
    {
        var p = new ProgressParser();
        Assert.Null(p.Feed("frame=3240"));
        Assert.Null(p.Feed("fps=143.2"));
        Assert.Null(p.Feed("out_time_us=54000000"));
        Assert.Null(p.Feed("total_size=N/A"));
        Assert.Null(p.Feed("speed=2.38x"));
        var snap = p.Feed("progress=continue");
        Assert.NotNull(snap);
        Assert.Equal(TimeSpan.FromSeconds(54), snap!.OutTime);
        Assert.Equal(2.38, snap.Speed, 2);
        Assert.Equal(143.2, snap.Fps, 1);
        Assert.False(snap.IsEnd);

        var (frac, remaining) = ProgressParser.Estimate(snap, TimeSpan.FromSeconds(90));
        Assert.Equal(0.6, frac, 3);
        Assert.Equal(15.1, remaining!.Value.TotalSeconds, 1);
    }

    [Fact]
    public void Legacy_out_time_ms_is_microseconds_and_end_is_flagged()
    {
        var p = new ProgressParser();
        p.Feed("out_time_ms=10000000");
        var snap = p.Feed("progress=end");
        Assert.Equal(TimeSpan.FromSeconds(10), snap!.OutTime);
        Assert.True(snap.IsEnd);
    }
}

public class AnalyzerTests
{
    [Fact]
    public void Parses_loudnorm_json_block_from_stderr()
    {
        const string stderr = """
        [Parsed_loudnorm_0 @ 0x55]
        {
        	"input_i" : "-23.54",
        	"input_tp" : "-4.20",
        	"input_lra" : "6.10",
        	"input_thresh" : "-34.01",
        	"output_i" : "-14.02",
        	"output_tp" : "-1.50",
        	"output_lra" : "5.20",
        	"output_thresh" : "-24.40",
        	"normalization_type" : "dynamic",
        	"target_offset" : "0.02"
        }
        """;
        var m = Analyzers.ParseLoudnorm(stderr);
        Assert.NotNull(m);
        Assert.Equal(-23.54, m!.InputI, 2);
        Assert.Equal(0.02, m.TargetOffset, 2);
    }

    [Fact]
    public void Silent_audio_measurement_is_rejected() =>
        Assert.Null(Analyzers.ParseLoudnorm("""{ "input_i" : "-inf", "input_tp" : "-inf", "input_lra" : "0.00", "input_thresh" : "-70.00", "target_offset" : "inf" }"""));

    [Fact]
    public void Cropdetect_picks_most_common_even_rect()
    {
        const string stderr = """
        [Parsed_cropdetect_0] x1:0 x2:1919 y1:138 y2:941 w:1920 h:800 x:0 y:140 pts:1 t:0.04 crop=1920:800:0:140
        [Parsed_cropdetect_0] x1:0 x2:1919 y1:138 y2:941 w:1920 h:800 x:0 y:140 pts:2 t:0.08 crop=1920:800:0:140
        [Parsed_cropdetect_0] x1:0 x2:1919 y1:0 y2:1079 w:1920 h:1080 x:0 y:0 pts:3 t:0.12 crop=1920:1080:0:0
        """;
        var c = Analyzers.ParseCropDetect(stderr, 1920, 1080);
        Assert.Equal(new CropRect(1920, 800, 0, 140), c);
    }

    [Fact]
    public void Cropdetect_ignores_negligible_crops() =>
        Assert.Null(Analyzers.ParseCropDetect("crop=1920:1072:0:4", 1920, 1080));
}

public class EncoderCatalogTests
{
    [Theory]
    [InlineData("libsvtav1", "SVT-AV1 · işlemci")]
    [InlineData("libsvtav1 · CRF 28", "SVT-AV1 · işlemci · CRF 28")]
    [InlineData("hevc_nvenc", "NVENC · ekran kartı")]
    [InlineData("h264_qsv", "Quick Sync · Intel")]
    [InlineData("av1_amf · CQ 30", "AMF · AMD · CQ 30")]
    [InlineData("copy", "Kopyala (yeniden kodlama yok)")]
    [InlineData("baska_kodlayici", "baska_kodlayici")]
    public void Recorded_encoder_is_shown_by_its_readable_name(string recorded, string shown) =>
        Assert.Equal(shown, ResolvedEncoder.DisplayNameOf(recorded));

    private const string EncodersOutput = """
    Encoders:
     V..... = Video
     ------
     V....D libx264              libx264 H.264 / AVC / MPEG-4 AVC / MPEG-4 part 10 (codec h264)
     V....D h264_nvenc           NVIDIA NVENC H.264 encoder (codec h264)
     V....D av1_nvenc            NVIDIA NVENC av1 encoder (codec av1)
     A....D aac                  AAC (Advanced Audio Coding)
    """;

    [Fact]
    public void Parses_encoder_names() =>
        Assert.Equal(["libx264", "h264_nvenc", "av1_nvenc", "aac"], EncoderCatalog.ParseEncoderList(EncodersOutput));

    [Fact]
    public void Auto_prefers_verified_gpu_then_falls_back_to_cpu()
    {
        var cat = new EncoderCatalog(["libx264", "h264_nvenc", "libsvtav1"]);
        Assert.Equal("h264_nvenc", cat.Resolve(Models.VideoCodec.H264, Models.EncoderBackend.Auto)!.Name);
        // AV1 NVENC doğrulanmadı (ör. RTX 30) → SVT-AV1
        var av1 = cat.Resolve(Models.VideoCodec.Av1, Models.EncoderBackend.Auto)!;
        Assert.Equal("libsvtav1", av1.Name);
        Assert.Equal(ResourceKind.Cpu, av1.Resource);
        Assert.Equal("libx264", cat.Resolve(Models.VideoCodec.H264, Models.EncoderBackend.Cpu)!.Name);
    }

    [Fact]
    public void Av1_uses_libaom_only_when_svt_is_missing_from_the_build()
    {
        string? Av1(params string[] encoders) => new EncoderCatalog(encoders).Resolve(Models.VideoCodec.Av1, Models.EncoderBackend.Auto)?.Name;
        Assert.Equal("libaom-av1", Av1("libx264", "libaom-av1"));
        Assert.Equal("libsvtav1", Av1("libaom-av1", "libsvtav1"));
        Assert.Equal("av1_nvenc", Av1("libaom-av1", "av1_nvenc"));
        Assert.Equal("libsvtav1", Av1("libx264")); // ikisi de yok: hata ffmpeg'den anlaşılır biçimde döner
    }

    [Theory]
    [InlineData(Models.VideoCodec.H264, "H.264")]
    [InlineData(Models.VideoCodec.Hevc, "HEVC")]
    [InlineData(Models.VideoCodec.Av1, "AV1")]
    [InlineData(Models.VideoCodec.Vp9, "VP9")]
    [InlineData(Models.VideoCodec.ProRes, "ProRes")]
    [InlineData(Models.VideoCodec.DnxHr, "DNxHR")]
    [InlineData(Models.VideoCodec.Ffv1, "FFV1")]
    public void Target_codec_is_shown_by_its_real_name(Models.VideoCodec codec, string expected) =>
        Assert.Equal(expected, Models.CodecNames.Pretty(codec));
}

public class ArgSplitterTests
{
    [Fact]
    public void Splits_with_quotes() =>
        Assert.Equal(["-metadata", "title=Kapadokya Turu", "-x", "a\"b"], ArgSplitter.Split("-metadata \"title=Kapadokya Turu\"  -x a\\\"b"));

    [Fact]
    public void Empty_is_empty() => Assert.Empty(ArgSplitter.Split("   "));
}
