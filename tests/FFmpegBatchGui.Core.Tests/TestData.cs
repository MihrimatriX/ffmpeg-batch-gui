using FFmpegBatchGui.Core.Models;
using FFmpegBatchGui.Core.Probing;

namespace FFmpegBatchGui.Core.Tests;

internal static class TestData
{
    public const string HdrJson = """
    {
      "streams": [
        { "index": 0, "codec_name": "hevc", "codec_type": "video", "profile": "Main 10", "width": 3840, "height": 2160,
          "pix_fmt": "yuv420p10le", "avg_frame_rate": "60000/1001", "r_frame_rate": "60000/1001",
          "color_range": "tv", "color_space": "bt2020nc", "color_transfer": "smpte2084", "color_primaries": "bt2020",
          "field_order": "progressive", "disposition": { "attached_pic": 0 } },
        { "index": 1, "codec_name": "eac3", "codec_type": "audio", "channels": 6, "channel_layout": "5.1(side)",
          "sample_rate": "48000", "bit_rate": "640000", "tags": { "language": "tur" } },
        { "index": 2, "codec_name": "aac", "codec_type": "audio", "channels": 2, "channel_layout": "stereo",
          "sample_rate": "48000", "bit_rate": "192000", "tags": { "language": "eng" } },
        { "index": 3, "codec_name": "hdmv_pgs_subtitle", "codec_type": "subtitle", "tags": { "language": "tur" } },
        { "index": 4, "codec_name": "subrip", "codec_type": "subtitle", "tags": { "language": "eng" } }
      ],
      "chapters": [ {}, {}, {} ],
      "format": { "format_name": "matroska,webm", "duration": "252.000000", "size": "10522669056", "bit_rate": "334051398" }
    }
    """;

    public const string SdrJson = """
    {
      "streams": [
        { "index": 0, "codec_name": "h264", "codec_type": "video", "width": 1920, "height": 1080,
          "pix_fmt": "yuv420p", "avg_frame_rate": "30/1", "field_order": "progressive" },
        { "index": 1, "codec_name": "aac", "codec_type": "audio", "channels": 2, "sample_rate": "44100", "bit_rate": "128000" }
      ],
      "format": { "format_name": "mov,mp4,m4a,3gp,3g2,mj2", "duration": "1335.0", "size": "1717986918" }
    }
    """;

    public static MediaInfo Hdr(string path = "kaynak.mkv") => FFprobeParser.Parse(path, HdrJson);
    public static MediaInfo Sdr(string path = "oyun.mp4") => FFprobeParser.Parse(path, SdrJson);

    public static string Join(IEnumerable<string> args) => string.Join(' ', args);
}
