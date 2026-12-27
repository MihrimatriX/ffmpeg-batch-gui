using System.Globalization;
using System.Text.Json;
using FFmpegBatchGui.Core.Models;

namespace FFmpegBatchGui.Core.Probing;

/// <summary>
/// <c>ffprobe -v error -print_format json -show_format -show_streams -show_chapters</c> çıktısını
/// <see cref="MediaInfo"/>'ya çevirir. Saf fonksiyon: test edilebilir, süreç çalıştırmaz.
/// </summary>
public static class FFprobeParser
{
    public static MediaInfo Parse(string path, string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        var video = new List<VideoStreamInfo>();
        var audio = new List<AudioStreamInfo>();
        var subs = new List<SubtitleStreamInfo>();
        var attachments = 0;
        var dataStreams = 0;

        if (root.TryGetProperty("streams", out var streams))
        {
            foreach (var s in streams.EnumerateArray())
            {
                var type = Str(s, "codec_type");
                var index = Int(s, "index");
                var codec = Str(s, "codec_name") ?? "";
                var tags = s.TryGetProperty("tags", out var t) ? t : default;
                var disposition = s.TryGetProperty("disposition", out var d) ? d : default;

                switch (type)
                {
                    case "video":
                        var pixFmt = Str(s, "pix_fmt") ?? "";
                        video.Add(new VideoStreamInfo
                        {
                            Index = index,
                            Codec = codec,
                            Profile = Str(s, "profile"),
                            Width = Int(s, "width"),
                            Height = Int(s, "height"),
                            FrameRate = ParseRate(Str(s, "avg_frame_rate")) is > 0 and var avg ? avg : ParseRate(Str(s, "r_frame_rate")),
                            PixelFormat = pixFmt,
                            BitDepth = BitDepthFrom(pixFmt, Str(s, "bits_per_raw_sample")),
                            ColorPrimaries = Str(s, "color_primaries"),
                            ColorTransfer = Str(s, "color_transfer"),
                            ColorSpace = Str(s, "color_space"),
                            ColorRange = Str(s, "color_range"),
                            FieldOrder = Str(s, "field_order"),
                            IsAttachedPicture = disposition.ValueKind == JsonValueKind.Object && Int(disposition, "attached_pic") == 1,
                            FrameCount = Long(s, "nb_frames"),
                            Rotation = RotationOf(s, tags)
                        });
                        break;
                    case "audio":
                        audio.Add(new AudioStreamInfo
                        {
                            Index = index,
                            Codec = codec,
                            Channels = Int(s, "channels"),
                            ChannelLayout = Str(s, "channel_layout"),
                            SampleRate = Int(s, "sample_rate"),
                            BitRate = Long(s, "bit_rate"),
                            Language = tags.ValueKind == JsonValueKind.Object ? Str(tags, "language") : null,
                            Title = tags.ValueKind == JsonValueKind.Object ? Str(tags, "title") : null,
                            IsDefault = disposition.ValueKind == JsonValueKind.Object && Int(disposition, "default") == 1
                        });
                        break;
                    case "subtitle":
                        subs.Add(new SubtitleStreamInfo
                        {
                            Index = index,
                            Codec = codec,
                            Language = tags.ValueKind == JsonValueKind.Object ? Str(tags, "language") : null,
                            Title = tags.ValueKind == JsonValueKind.Object ? Str(tags, "title") : null,
                            IsDefault = disposition.ValueKind == JsonValueKind.Object && Int(disposition, "default") == 1,
                            IsForced = disposition.ValueKind == JsonValueKind.Object && Int(disposition, "forced") == 1
                        });
                        break;
                    case "attachment":
                        attachments++;
                        break;
                    // MOV/MP4'te zaman kodu (tmcd) ve bölüm adları (text) da veri akışı olarak görünür.
                    case "data" when Str(s, "codec_tag_string") is not ("tmcd" or "text"):
                        dataStreams++;
                        break;
                }
            }
        }

        var format = root.TryGetProperty("format", out var f) ? f : default;
        var duration = format.ValueKind == JsonValueKind.Object ? Dbl(format, "duration") : 0;
        if (duration <= 0 && streams.ValueKind == JsonValueKind.Array)
            duration = streams.EnumerateArray().Select(s => Dbl(s, "duration")).DefaultIfEmpty(0).Max();

        return new MediaInfo
        {
            Path = path,
            Duration = TimeSpan.FromSeconds(Math.Max(0, duration)),
            SizeBytes = format.ValueKind == JsonValueKind.Object ? Long(format, "size") : 0,
            FormatName = format.ValueKind == JsonValueKind.Object ? Str(format, "format_name") ?? "" : "",
            BitRate = format.ValueKind == JsonValueKind.Object ? Long(format, "bit_rate") : 0,
            ChapterCount = root.TryGetProperty("chapters", out var ch) && ch.ValueKind == JsonValueKind.Array ? ch.GetArrayLength() : 0,
            AttachmentCount = attachments,
            DataStreamCount = dataStreams,
            Video = video,
            Audio = audio,
            Subtitles = subs
        };
    }

    /// <summary>
    /// Döndürme bilgisi yeni dosyalarda "Display Matrix" yan verisinde, eski telefon kayıtlarında "rotate" etiketindedir.
    /// </summary>
    private static int RotationOf(JsonElement stream, JsonElement tags)
    {
        if (stream.TryGetProperty("side_data_list", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in list.EnumerateArray())
                if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("rotation", out _))
                    return (int)Math.Round(Dbl(item, "rotation"));
        }
        return tags.ValueKind == JsonValueKind.Object ? (int)Math.Round(Dbl(tags, "rotate")) : 0;
    }

    public static double ParseRate(string? rate)
    {
        if (string.IsNullOrEmpty(rate)) return 0;
        var parts = rate.Split('/');
        if (parts.Length == 2
            && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var n)
            && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var d)
            && d != 0)
            return n / d;
        return double.TryParse(rate, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
    }

    private static int BitDepthFrom(string pixFmt, string? rawBits)
    {
        if (int.TryParse(rawBits, out var b) && b > 0) return b;
        if (pixFmt.Contains("12")) return 12;
        if (pixFmt.Contains("10") || pixFmt.StartsWith("p010", StringComparison.Ordinal)) return 10;
        return 8;
    }

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v)
            ? v.ValueKind == JsonValueKind.String ? v.GetString() : v.ToString()
            : null;

    private static int Int(JsonElement e, string name) =>
        int.TryParse(Str(e, name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0;

    private static long Long(JsonElement e, string name) =>
        long.TryParse(Str(e, name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0;

    private static double Dbl(JsonElement e, string name) =>
        double.TryParse(Str(e, name), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
}
