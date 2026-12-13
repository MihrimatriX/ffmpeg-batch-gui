namespace FFmpegBatchGui.Core.Processes;

/// <summary>ffmpeg / ffprobe yürütülebilirlerini bulur: ayar → uygulama klasörü → uygulamanın indirdiği kopya → PATH.</summary>
public sealed class FFmpegLocator
{
    private readonly Func<string> _configuredFfmpeg;
    private readonly Func<string> _configuredFfprobe;

    public FFmpegLocator(Func<string>? configuredFfmpeg = null, Func<string>? configuredFfprobe = null)
    {
        _configuredFfmpeg = configuredFfmpeg ?? (() => "");
        _configuredFfprobe = configuredFfprobe ?? (() => "");
    }

    public string? FFmpeg => Find("ffmpeg", _configuredFfmpeg());
    public string? FFprobe => Find("ffprobe", _configuredFfprobe());

    public bool IsAvailable => FFmpeg is not null && FFprobe is not null;

    private static string? Find(string tool, string configured)
    {
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured)) return configured;

        var exe = OperatingSystem.IsWindows() ? tool + ".exe" : tool;
        var baseDir = AppContext.BaseDirectory;
        foreach (var candidate in new[]
                 {
                     Path.Combine(baseDir, exe),
                     Path.Combine(baseDir, "ffmpeg", exe),
                     Path.Combine(baseDir, "ffmpeg", "bin", exe),
                     // "FFmpeg'i indir" düğmesinin kurduğu kopya
                     Path.Combine(FFmpegInstaller.DefaultFolder, "bin", exe),
                     // Eski sürümlerin indirdiği kopya (taşınamadıysa hâlâ orada olabilir; yalnızca okunur)
                     Path.Combine(AppPaths.LegacyFFmpeg, "bin", exe)
                 })
        {
            if (File.Exists(candidate)) return candidate;
        }

        var pathVar = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var full = Path.Combine(dir.Trim('"'), exe);
                if (File.Exists(full)) return full;
            }
            catch (ArgumentException) { /* bozuk PATH girdisi */ }
        }
        return null;
    }
}
