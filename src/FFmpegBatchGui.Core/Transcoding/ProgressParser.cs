using System.Globalization;

namespace FFmpegBatchGui.Core.Transcoding;

public sealed record ProgressSnapshot(TimeSpan OutTime, double Fps, double Speed, long TotalSizeBytes, long Frame, bool IsEnd);

/// <summary>
/// <c>-progress pipe:1</c> çıktısını ayrıştırır. ffmpeg her blokta key=value satırları yazar ve
/// bloğu "progress=continue" ya da "progress=end" ile kapatır; yalnızca blok sonunda anlık görüntü döner.
/// Not: eski sürümlerde "out_time_ms" adına rağmen mikrosaniyedir, bu yüzden önce out_time_us okunur.
/// </summary>
public sealed class ProgressParser
{
    private long _outTimeUs = -1;
    private long _outTimeMsLegacy = -1;
    private string? _outTime;
    private double _fps;
    private double _speed;
    private long _size;
    private long _frame;

    public ProgressSnapshot? Feed(string line)
    {
        var eq = line.IndexOf('=');
        if (eq <= 0) return null;
        var key = line.AsSpan(0, eq).Trim();
        var value = line.AsSpan(eq + 1).Trim();

        switch (key)
        {
            case "out_time_us": _outTimeUs = ParseLong(value); break;
            case "out_time_ms": _outTimeMsLegacy = ParseLong(value); break;
            case "out_time": _outTime = value.ToString(); break;
            case "fps": _fps = ParseDouble(value); break;
            case "speed": _speed = ParseDouble(value.TrimEnd('x')); break;
            case "total_size": _size = ParseLong(value); break;
            case "frame": _frame = ParseLong(value); break;
            case "progress":
                var end = value.SequenceEqual("end");
                return new ProgressSnapshot(CurrentTime(), _fps, _speed, _size, _frame, end);
        }
        return null;
    }

    private TimeSpan CurrentTime()
    {
        if (_outTimeUs >= 0) return TimeSpan.FromMicroseconds(_outTimeUs);
        if (_outTimeMsLegacy >= 0) return TimeSpan.FromMicroseconds(_outTimeMsLegacy);
        if (_outTime is not null && TimeSpan.TryParse(_outTime, CultureInfo.InvariantCulture, out var t) && t >= TimeSpan.Zero) return t;
        return TimeSpan.Zero;
    }

    private static long ParseLong(ReadOnlySpan<char> s) =>
        long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) && v >= 0 ? v : -1;

    private static double ParseDouble(ReadOnlySpan<char> s) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;

    /// <summary>İlerleme oranı (0..1) ve kalan süre tahmini.</summary>
    public static (double Fraction, TimeSpan? Remaining) Estimate(ProgressSnapshot p, TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero) return (0, null);
        var fraction = Math.Clamp(p.OutTime.TotalSeconds / duration.TotalSeconds, 0, 1);
        TimeSpan? remaining = p.Speed > 0.01
            ? TimeSpan.FromSeconds((duration - p.OutTime).TotalSeconds / p.Speed)
            : null;
        if (remaining < TimeSpan.Zero) remaining = TimeSpan.Zero;
        return (fraction, remaining);
    }
}
