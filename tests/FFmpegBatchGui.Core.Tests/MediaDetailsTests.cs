using FFmpegBatchGui.Core.Models;
using FFmpegBatchGui.Core.Probing;
using FFmpegBatchGui.Core.Transcoding;

namespace FFmpegBatchGui.Core.Tests;

/// <summary>Yan paneldeki "Medya ayrıntıları" tablosu: ffprobe analizinin okunur hali.</summary>
public class MediaDetailsTests
{
    private static string Row(IReadOnlyList<MediaDetailRow> rows, string label) => rows.Single(r => r.Label == label).Value;

    [Fact]
    public void Hdr_film_lists_every_track_on_its_own_row()
    {
        var rows = MediaDetails.Describe(TestData.Hdr("Film.mkv"));

        Assert.Equal(["Dosya", "Video", "Ses 1", "Ses 2", "Altyazı 1", "Altyazı 2", "Bölümler"], rows.Select(r => r.Label));
        Assert.Equal("MKV · 4:12 · 9,80 GB · 334.051 kbps (toplam)", Row(rows, "Dosya"));
        Assert.Equal("HEVC (Main 10) · 3840×2160 · 59,94 fps · 10-bit · HDR (PQ, BT.2020) · yuv420p10le", Row(rows, "Video"));
        Assert.Equal("E-AC-3 · 5.1 · 48 kHz · 640 kbps · Türkçe (tr)", Row(rows, "Ses 1"));
        Assert.Equal("AAC · stereo · 48 kHz · 192 kbps · İngilizce (en)", Row(rows, "Ses 2"));
        // Resim tabanlı altyazı MP4'e yazılamaz; ayrım burada görünür.
        Assert.Equal("PGS · resim · Türkçe (tr)", Row(rows, "Altyazı 1"));
        Assert.Equal("SRT · metin · İngilizce (en)", Row(rows, "Altyazı 2"));
        Assert.Equal("3 bölüm işareti", Row(rows, "Bölümler"));
    }

    [Fact]
    public void Single_tracks_are_not_numbered_and_missing_facts_are_left_out()
    {
        var rows = MediaDetails.Describe(TestData.Sdr());

        Assert.Equal(["Dosya", "Video", "Ses"], rows.Select(r => r.Label));
        Assert.Equal("MP4 · 22:15 · 1,60 GB", Row(rows, "Dosya"));          // toplam bit hızı yazılmamış
        Assert.Equal("H.264 · 1920×1080 · 30 fps · 8-bit · SDR · yuv420p", Row(rows, "Video"));
        Assert.Equal("AAC · stereo · 44,1 kHz · 128 kbps · dili belirtilmemiş", Row(rows, "Ses"));
    }

    [Fact]
    public void Phone_video_interlaced_tape_and_track_flags_are_spelled_out()
    {
        var m = FFprobeParser.Parse("C:\\Telefon\\VID_0001.mov", """
            {
              "streams": [
                { "index": 0, "codec_name": "hevc", "codec_type": "video", "width": 1920, "height": 1080, "pix_fmt": "yuv420p10le",
                  "avg_frame_rate": "30/1", "color_transfer": "arib-std-b67", "color_primaries": "bt2020", "field_order": "tt",
                  "side_data_list": [ { "side_data_type": "Display Matrix", "rotation": -90 } ] },
                { "index": 1, "codec_name": "aac", "codec_type": "audio", "channels": 1, "sample_rate": "48000",
                  "tags": { "language": "tur", "title": " Yorum " }, "disposition": { "default": 1 } },
                { "index": 2, "codec_name": "truehd", "codec_type": "audio", "channels": 8, "sample_rate": "96000" },
                { "index": 3, "codec_name": "pcm_s16le", "codec_type": "audio", "channels": 4, "sample_rate": "48000" },
                { "index": 4, "codec_name": "mov_text", "codec_type": "subtitle", "tags": { "language": "eng", "title": "SDH" }, "disposition": { "default": 1, "forced": 1 } },
                { "index": 5, "codec_name": "mjpeg", "codec_type": "video", "width": 600, "height": 600, "disposition": { "attached_pic": 1 } }
              ],
              "format": { "format_name": "mov,mp4,m4a,3gp,3g2,mj2", "duration": "7325.4", "size": "5242880" }
            }
            """);

        var rows = MediaDetails.Describe(m);

        Assert.Equal("MOV · 2:02:05 · 5,0 MB", Row(rows, "Dosya"));
        Assert.Equal("HEVC · 1920×1080 · 30 fps · 10-bit · HDR (HLG, BT.2020) · geçmeli (interlaced) · 90° döndürülerek gösterilir (1080×1920) · yuv420p10le", Row(rows, "Video"));
        Assert.Equal("AAC · mono · 48 kHz · Türkçe (tr) · “Yorum” · varsayılan", Row(rows, "Ses 1"));
        Assert.Equal("TrueHD · 7.1 · 96 kHz · dili belirtilmemiş", Row(rows, "Ses 2"));
        Assert.Equal("PCM · 4 kanal · 48 kHz · dili belirtilmemiş", Row(rows, "Ses 3"));
        Assert.Equal("MP4 metni · metin · İngilizce (en) · “SDH” · zorunlu · varsayılan", Row(rows, "Altyazı"));
        // Kapak resmi video sayılmaz; ayrı satırda durur.
        Assert.Equal("MJPEG · 600×600", Row(rows, "Kapak resmi"));
    }

    [Fact]
    public void Joined_job_lists_its_parts_and_how_they_will_be_joined()
    {
        MediaInfo Part(string path, int height) => FFprobeParser.Parse(path, $$"""
            {
              "streams": [ { "index": 0, "codec_name": "h264", "codec_type": "video", "width": {{height * 16 / 9}}, "height": {{height}}, "pix_fmt": "yuv420p", "avg_frame_rate": "30/1" } ],
              "format": { "format_name": "mov,mp4", "duration": "90", "size": "31457280" }
            }
            """);

        var same = MediaDetails.Describe(MergePlan.Combine([Part("gezi 1.mp4", 1080), Part("gezi 2.mp4", 1080)]));
        var mixed = MediaDetails.Describe(MergePlan.Combine([Part("gezi 1.mp4", 1080), Part("gezi 2.mp4", 720)]));

        Assert.Equal(["Birleştirme", "1. dosya", "2. dosya", "Toplam", "Video"], same.Select(r => r.Label));
        Assert.Equal("2 dosya, aynı biçimde; yeniden kodlamadan eklenebilir", Row(same, "Birleştirme"));
        Assert.Equal("gezi 2.mp4 · H.264 1080p · 1:30 · 30 MB", Row(same, "2. dosya"));
        Assert.Equal("3:00 · 60 MB", Row(same, "Toplam"));
        Assert.Equal("2 dosya, biçimleri farklı (çözünürlük farklı: 1920×1080 ve 1280×720); yeniden kodlanarak eklenir", Row(mixed, "Birleştirme"));
        Assert.Equal("gezi 2.mp4 · H.264 720p · 1:30 · 30 MB", Row(mixed, "2. dosya"));
    }

    [Fact]
    public void Song_with_nothing_but_audio_still_makes_a_table_and_copies_as_plain_text()
    {
        var m = FFprobeParser.Parse("şarkı.mp3", """
            {
              "streams": [ { "index": 0, "codec_name": "mp3", "codec_type": "audio", "channels": 2, "sample_rate": "44100", "bit_rate": "320000" } ],
              "format": { "format_name": "mp3", "duration": "185", "size": "7400000", "bit_rate": "320000" }
            }
            """);

        var rows = MediaDetails.Describe(m);

        Assert.Equal($"Dosya: MP3 · 3:05 · 7,1 MB · 320 kbps (toplam){Environment.NewLine}Ses: MP3 · stereo · 44,1 kHz · 320 kbps · dili belirtilmemiş", MediaDetails.ToText(rows));
    }
}
