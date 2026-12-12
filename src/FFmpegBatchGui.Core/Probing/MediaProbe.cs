using System.Globalization;
using FFmpegBatchGui.Core.Models;
using FFmpegBatchGui.Core.Processes;

namespace FFmpegBatchGui.Core.Probing;

/// <summary>ffprobe ile analiz, küçük resim ve çıktı doğrulaması.</summary>
public sealed class MediaProbe(FFmpegLocator locator)
{
    public static readonly HashSet<string> MediaExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".mov", ".avi", ".wmv", ".webm", ".m4v", ".mpg", ".mpeg", ".ts", ".m2ts", ".mts",
        ".flv", ".mxf", ".3gp", ".ogv", ".vob", ".mp3", ".m4a", ".aac", ".flac", ".wav", ".ogg", ".opus", ".wma"
    };

    public static bool IsMediaFile(string path) => MediaExtensions.Contains(Path.GetExtension(path));

    public async Task<MediaInfo> ProbeAsync(string path, CancellationToken ct)
    {
        var ffprobe = locator.FFprobe ?? throw new FileNotFoundException(Loc.T("ffprobe bulunamadı. Ayarlar'dan FFmpeg klasörünü seçin."));
        var (code, stdout, stderr) = await ProcessRunner.CaptureAsync(ffprobe,
            ["-v", "error", "-print_format", "json", "-show_format", "-show_streams", "-show_chapters", path], ct).ConfigureAwait(false);
        if (code != 0 || string.IsNullOrWhiteSpace(stdout))
            throw new InvalidDataException(string.IsNullOrWhiteSpace(stderr) ? Loc.T("Dosya okunamadı.") : stderr.Trim());
        return FFprobeParser.Parse(path, stdout);
    }

    /// <summary>Videonun %15'inden 480 px genişlikte bir kare alır (liste satırında küçük, yan panelde büyük gösterilir).</summary>
    public async Task<string?> CreateThumbnailAsync(MediaInfo media, string cacheDir, CancellationToken ct)
    {
        var ffmpeg = locator.FFmpeg;
        if (ffmpeg is null || media.Video.Count == 0) return null;
        Directory.CreateDirectory(cacheDir);
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(media.Path + media.SizeBytes)))[..16];
        // Ad genişliği de taşır: eski, 160 px'lik önbellek dosyaları büyük gösterimde bulanık kalırdı.
        var output = Path.Combine(cacheDir, hash + "-480.jpg");
        if (File.Exists(output)) return output;

        // Kapak resmi tek karedir; ileri sarılırsa hiç kare çıkmaz.
        var at = media.PrimaryVideo is not null && media.Duration.TotalSeconds > 4 ? media.Duration.TotalSeconds * 0.15 : 0;
        var (code, _, _) = await ProcessRunner.CaptureAsync(ffmpeg,
            ["-hide_banner", "-loglevel", "error", "-ss", at.ToString("0.##", CultureInfo.InvariantCulture), "-i", media.Path,
             "-frames:v", "1", "-vf", "scale=480:-2", "-q:v", "4", "-y", output], ct, TimeSpan.FromSeconds(30)).ConfigureAwait(false);
        return code == 0 && File.Exists(output) ? output : null;
    }

    public sealed record VerificationResult(bool Ok, string Message);

    /// <summary>Çıktının süresi ve akış sayısı beklenenle eşleşiyor mu?</summary>
    public async Task<VerificationResult> VerifyAsync(string output, TimeSpan expectedDuration, bool expectVideo, int expectedAudio, CancellationToken ct, TimeSpan? durationTolerance = null)
    {
        MediaInfo info;
        try { info = await ProbeAsync(output, ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException) { return new(false, Loc.T("Çıktı okunamadı: ") + ex.Message); }

        if (expectVideo && info.PrimaryVideo is null) return new(false, Loc.T("Çıktıda video akışı yok."));
        if (info.Audio.Count < expectedAudio) return new(false, Loc.T("Çıktıda {0} ses akışı bekleniyordu, {1} bulundu.", expectedAudio, info.Audio.Count));

        var tolerance = Math.Max(durationTolerance?.TotalSeconds ?? 1.0, expectedDuration.TotalSeconds * 0.02);
        if (expectedDuration > TimeSpan.Zero && Math.Abs(info.Duration.TotalSeconds - expectedDuration.TotalSeconds) > tolerance)
            return new(false, Loc.T("Süre uyuşmuyor: beklenen {0:hh\\:mm\\:ss}, çıktı {1:hh\\:mm\\:ss}.", expectedDuration, info.Duration));

        return new(true, Loc.T("Doğrulandı: {0:hh\\:mm\\:ss}, {1} video, {2} ses akışı.", info.Duration, info.Video.Count, info.Audio.Count));
    }
}
