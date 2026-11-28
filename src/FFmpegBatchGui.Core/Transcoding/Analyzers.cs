using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using FFmpegBatchGui.Core.Models;
using FFmpegBatchGui.Core.Processes;

namespace FFmpegBatchGui.Core.Transcoding;

public sealed record LoudnormMeasurement(double InputI, double InputTp, double InputLra, double InputThresh, double TargetOffset);

public sealed record CropRect(int Width, int Height, int X, int Y)
{
    public string Filter => $"crop={Width}:{Height}:{X}:{Y}";
}

/// <summary>Kodlamadan önce yapılan ölçüm geçişleri: loudnorm ölçümü ve siyah bant tespiti.</summary>
public static partial class Analyzers
{
    /// <summary>loudnorm'un print_format=json çıktısını (stderr'in sonundaki JSON bloğu) okur.</summary>
    public static LoudnormMeasurement? ParseLoudnorm(string stderr)
    {
        var start = stderr.LastIndexOf('{');
        var end = stderr.LastIndexOf('}');
        if (start < 0 || end <= start) return null;
        try
        {
            using var doc = JsonDocument.Parse(stderr[start..(end + 1)]);
            var r = doc.RootElement;
            double D(string n) => double.Parse(r.GetProperty(n).GetString()!, CultureInfo.InvariantCulture);
            var m = new LoudnormMeasurement(D("input_i"), D("input_tp"), D("input_lra"), D("input_thresh"), D("target_offset"));
            // Sessiz parçada ölçüm -inf döner; ikinci geçişte kullanılamaz.
            return double.IsFinite(m.InputI) && double.IsFinite(m.InputTp) ? m : null;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or FormatException or InvalidOperationException)
        {
            return null;
        }
    }

    [GeneratedRegex(@"crop=(\d+):(\d+):(\d+):(\d+)")]
    private static partial Regex CropRegex();

    /// <summary>cropdetect satırlarından en sık görülen kırpma değerini seçer (tek karelik yanılmalara karşı).</summary>
    public static CropRect? ParseCropDetect(string stderr, int sourceWidth, int sourceHeight)
    {
        var votes = CropRegex().Matches(stderr)
            .Select(m => new CropRect(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value), int.Parse(m.Groups[4].Value)))
            .Where(c => c.Width > 0 && c.Height > 0)
            .GroupBy(c => c)
            .OrderByDescending(g => g.Count())
            .FirstOrDefault()?.Key;
        if (votes is null) return null;
        // %2'den az kazanç varsa kırpmaya değmez
        if (votes.Width >= sourceWidth * 0.98 && votes.Height >= sourceHeight * 0.98) return null;
        // Kodlayıcılar çift boyut ister
        return votes with { Width = votes.Width & ~1, Height = votes.Height & ~1 };
    }

    /// <summary>
    /// Ölçüm geçişlerinin girişi. Aynı biçimli dosyalar birleştiriliyorsa ölçüm de birleşmiş bütün üzerinde,
    /// liste dosyasından yapılır; yoksa yalnızca ilk parça ölçülmüş olurdu.
    /// </summary>
    private static IEnumerable<string> Input(MediaInfo media, string? concatList, double? seek)
    {
        var args = new List<string>();
        if (concatList is not null) args.AddRange(["-f", "concat", "-safe", "0"]);
        if (seek is > 0) args.AddRange(["-ss", Fmt(seek.Value)]);
        args.AddRange(["-i", concatList ?? media.Path]);
        return args;
    }

    public static async Task<LoudnormMeasurement?> MeasureLoudnessAsync(string ffmpeg, MediaInfo media, EncodeSettings s, CancellationToken ct, string? concatList = null)
    {
        // Çıktıya girecek ilk parça ölçülür: dile göre seçimde bu, dosyadaki ilk parça olmayabilir.
        var track = TrackSelector.Audio(s, media).FirstOrDefault();
        if (track is null) return null;
        var args = new List<string> { "-hide_banner", "-nostats" };
        args.AddRange(Input(media, concatList, s.TrimStart));
        if (s.TrimEnd is > 0) args.AddRange(["-t", Fmt(s.TrimEnd.Value - (s.TrimStart ?? 0))]);
        args.AddRange(["-map", $"0:{track.Index}", "-vn", "-sn",
            "-af", $"loudnorm=I={Fmt(s.Audio.TargetLufs)}:TP={Fmt(s.Audio.TruePeak)}:LRA=11:print_format=json",
            "-f", "null", "-"]);
        var (_, _, stderr) = await ProcessRunner.CaptureAsync(ffmpeg, args, ct, TimeSpan.FromHours(2)).ConfigureAwait(false);
        return ParseLoudnorm(stderr);
    }

    public static async Task<CropRect?> DetectCropAsync(string ffmpeg, MediaInfo media, CancellationToken ct, string? concatList = null)
    {
        var v = media.PrimaryVideo;
        if (v is null || media.Duration.TotalSeconds < 1) return null;
        // Videonun 5 farklı noktasından 2'şer saniye örnek alınır
        var all = new System.Text.StringBuilder();
        for (var i = 1; i <= 5; i++)
        {
            var at = media.Duration.TotalSeconds * i / 6;
            string[] args = ["-hide_banner", "-nostats", .. Input(media, concatList, at), "-t", "2",
                             "-vf", "cropdetect=limit=24:round=2:reset=0", "-an", "-sn", "-f", "null", "-"];
            var (_, _, stderr) = await ProcessRunner.CaptureAsync(ffmpeg, args, ct, TimeSpan.FromMinutes(2)).ConfigureAwait(false);
            all.Append(stderr);
        }
        // cropdetect, döndürme uygulandıktan sonraki (görünen) boyutu görür.
        return ParseCropDetect(all.ToString(), v.DisplayWidth, v.DisplayHeight);
    }

    internal static string Fmt(double d) => d.ToString("0.###", CultureInfo.InvariantCulture);
}
