namespace FFmpegBatchGui.Core.Models;

/// <summary>Birden çok dosya nasıl uç uca eklenecek? Ayrıntı için <see cref="Transcoding.MergePlan"/>.</summary>
public enum MergeMode { None, Demuxer, Filter }

/// <summary>ffprobe çıktısından üretilen, dosyanın değişmez analiz sonucu.</summary>
public sealed record MediaInfo
{
    public required string Path { get; init; }
    public TimeSpan Duration { get; init; }
    public long SizeBytes { get; init; }
    public string FormatName { get; init; } = "";
    public long BitRate { get; init; }
    public int ChapterCount { get; init; }
    /// <summary>MKV'ye gömülü yazı tipleri gibi ek dosyalar (ASS altyazıların doğru görünmesi için gerekir).</summary>
    public int AttachmentCount { get; init; }
    /// <summary>Görüntü, ses ya da altyazı olmayan akışlar: aksiyon kamerası ve drone telemetrisi, GPS. Zaman kodu ve bölüm adları sayılmaz.</summary>
    public int DataStreamCount { get; init; }
    public IReadOnlyList<VideoStreamInfo> Video { get; init; } = [];
    public IReadOnlyList<AudioStreamInfo> Audio { get; init; } = [];
    public IReadOnlyList<SubtitleStreamInfo> Subtitles { get; init; } = [];

    /// <summary>
    /// Birleştirilen işte sırayla eklenecek dosyalar; tek dosyada boştur. Birleşik analizde süre ve boyut parçaların
    /// toplamı, akışlar ilk parçanınkidir; böylece kuyruğun geri kalanı onu tek dosya gibi kullanır.
    /// </summary>
    public IReadOnlyList<MediaInfo> Parts { get; init; } = [];
    public MergeMode Merge { get; init; }
    /// <summary>Parçalar neden yeniden kodlamadan birleştirilemiyor? Aynı biçimdeyse null.</summary>
    public string? MergeDifference { get; init; }
    public bool IsMerged => Parts.Count > 1;

    /// <summary>Gerçek video akışı. MP3/M4A içindeki kapak resmi video sayılmaz.</summary>
    public VideoStreamInfo? PrimaryVideo => Video.FirstOrDefault(v => !v.IsAttachedPicture);
    /// <summary>Ses dosyasına gömülü kapak resmi (küçük resim için).</summary>
    public VideoStreamInfo? CoverArt => Video.FirstOrDefault(v => v.IsAttachedPicture);
    public bool HasVideo => PrimaryVideo is not null;
    public bool HasAudio => Audio.Count > 0;

    /// <summary>"ProRes 4K", "H.264 1080p" gibi kısa, okunur özet.</summary>
    public string ShortDescription
    {
        get
        {
            if (PrimaryVideo is { } v) return $"{CodecNames.Pretty(v.Codec)} {v.ResolutionLabel}";
            if (Audio.FirstOrDefault() is { } a) return Loc.T("{0} ses", CodecNames.Pretty(a.Codec));
            return FormatName;
        }
    }
}

public sealed record VideoStreamInfo
{
    public int Index { get; init; }
    public string Codec { get; init; } = "";
    public string? Profile { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public double FrameRate { get; init; }
    public string PixelFormat { get; init; } = "";
    public int BitDepth { get; init; } = 8;
    public string? ColorPrimaries { get; init; }
    public string? ColorTransfer { get; init; }
    public string? ColorSpace { get; init; }
    public string? ColorRange { get; init; }
    public string? FieldOrder { get; init; }
    public bool IsAttachedPicture { get; init; }
    public long FrameCount { get; init; }
    /// <summary>Telefon videolarındaki döndürme bilgisi (derece). ffmpeg kareleri filtrelerden önce buna göre çevirir.</summary>
    public int Rotation { get; init; }

    private bool IsSideways => Math.Abs(Rotation) % 180 == 90;
    /// <summary>Filtrelerin gördüğü (döndürme uygulanmış) genişlik ve yükseklik.</summary>
    public int DisplayWidth => IsSideways ? Height : Width;
    public int DisplayHeight => IsSideways ? Width : Height;

    public bool IsHdr => ColorTransfer is "smpte2084" or "arib-std-b67";
    public bool IsInterlaced => FieldOrder is "tt" or "bb" or "tb" or "bt";

    public string ResolutionLabel => (Width, Height) switch
    {
        (>= 3800, _) or (_, >= 2100) => "4K",
        (_, >= 1400) => "1440p",
        (_, >= 1000) => "1080p",
        (_, >= 700) => "720p",
        (_, >= 470) => "480p",
        _ => $"{Width}×{Height}"
    };
}

public sealed record AudioStreamInfo
{
    public int Index { get; init; }
    public string Codec { get; init; } = "";
    public int Channels { get; init; }
    public string? ChannelLayout { get; init; }
    public int SampleRate { get; init; }
    public long BitRate { get; init; }
    public string? Language { get; init; }
    public string? Title { get; init; }
    public bool IsDefault { get; init; }
}

public sealed record SubtitleStreamInfo
{
    public int Index { get; init; }
    public string Codec { get; init; } = "";
    public string? Language { get; init; }
    public string? Title { get; init; }

    /// <summary>Metin tabanlı mı (srt/ass/mov_text/webvtt)? PGS/DVD gibi resim altyazılar MP4'e yazılamaz.</summary>
    public bool IsText => Codec is "subrip" or "srt" or "ass" or "ssa" or "mov_text" or "webvtt" or "text";
    public bool IsDefault { get; init; }
    public bool IsForced { get; init; }
}

public static class CodecNames
{
    /// <summary>Hedef codec'in ekranda yazılan adı ("Av1", "Hevc" gibi kod adları kullanıcıya gösterilmez).</summary>
    public static string Pretty(VideoCodec codec) => codec switch
    {
        VideoCodec.DnxHr => "DNxHR",
        VideoCodec.Copy => Loc.T("Kopya"),
        _ => Pretty(codec.ToString().ToLowerInvariant())
    };

    public static string Pretty(string codec) => codec switch
    {
        "h264" => "H.264",
        "hevc" => "HEVC",
        "av1" => "AV1",
        "vp9" => "VP9",
        "vp8" => "VP8",
        "prores" => "ProRes",
        "dnxhd" => "DNxHD/HR",
        "gif" => "GIF",
        "alac" => "ALAC",
        "vorbis" => "Vorbis",
        "truehd" => "TrueHD",
        "ffv1" => "FFV1",
        "mpeg2video" => "MPEG-2",
        "mpeg4" => "MPEG-4",
        "aac" => "AAC",
        "opus" => "Opus",
        "flac" => "FLAC",
        "mp3" => "MP3",
        "ac3" => "AC-3",
        "eac3" => "E-AC-3",
        "dts" => "DTS",
        _ when codec.StartsWith("pcm_", StringComparison.Ordinal) => "PCM",
        _ => codec.ToUpperInvariant()
    };
}
