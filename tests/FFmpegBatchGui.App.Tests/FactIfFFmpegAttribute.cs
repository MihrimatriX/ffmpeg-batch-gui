using FFmpegBatchGui.Core.Processes;

namespace FFmpegBatchGui.App.Tests;

/// <summary>
/// Gerçek FFmpeg çalıştıran arayüz testi. FFmpeg kurulu değilse atlanır; Windows derlemesinde (CI) kuruludur,
/// yani orada her zaman çalışır.
/// </summary>
public sealed class FactIfFFmpegAttribute : FactAttribute
{
    public FactIfFFmpegAttribute()
    {
        if (!new FFmpegLocator().IsAvailable) Skip = "ffmpeg/ffprobe bulunamadı";
    }
}
