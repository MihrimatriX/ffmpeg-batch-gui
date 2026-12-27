using System.Collections.Concurrent;
using FFmpegBatchGui.Core.Models;
using FFmpegBatchGui.Core.Queue;

namespace FFmpegBatchGui.Core.Tests;

/// <summary>İzlenen klasörler: neyin, ne zaman bildirildiği. FFmpeg gerekmez; dosyaların içeriğine bakılmaz.</summary>
public sealed class WatchFolderTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ffbatch-watch-" + Guid.NewGuid().ToString("N"));
    private readonly ConcurrentQueue<string> _seen = new();

    public WatchFolderTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private WatchFolderService Watch(WatchFolderRule rule, Func<string, bool>? ignore = null)
    {
        var w = new WatchFolderService(TimeSpan.FromMilliseconds(100), ignore, retryAfter: TimeSpan.FromMilliseconds(200));
        w.FileReady += (path, _) => _seen.Enqueue(Path.GetFileName(path));
        w.Apply([rule]);
        return w;
    }

    private async Task Until(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (!condition() && DateTime.UtcNow < deadline) await Task.Delay(50);
        Assert.True(condition(), "Bildirilenler: " + string.Join(", ", _seen));
    }

    [Fact]
    public async Task Reports_new_media_once_and_skips_partial_ignored_and_other_files()
    {
        using var w = Watch(new WatchFolderRule { Folder = _dir }, p => p.EndsWith("bizim.mp4", StringComparison.Ordinal));
        foreach (var name in new[] { "bizim.mp4", "yarım.part.mp4", "notlar.txt", "yeni.mp4" })
            await File.WriteAllTextAsync(Path.Combine(_dir, name), "veri");

        await Until(() => _seen.Contains("yeni.mp4"));
        await Task.Delay(2500);
        Assert.Equal(["yeni.mp4"], _seen);
    }

    [Fact]
    public async Task Folder_moved_in_as_a_whole_is_scanned()
    {
        var outside = _dir + "-dışarı";
        Directory.CreateDirectory(Path.Combine(outside, "Kart", "DCIM"));
        await File.WriteAllTextAsync(Path.Combine(outside, "Kart", "DCIM", "klip.mov"), "veri");
        try
        {
            using var w = Watch(new WatchFolderRule { Folder = _dir });
            Directory.Move(Path.Combine(outside, "Kart"), Path.Combine(_dir, "Kart"));
            await Until(() => _seen.Contains("klip.mov"));
            Assert.Single(_seen);
        }
        finally { Directory.Delete(outside, true); }
    }

    [Fact]
    public async Task Folder_that_appears_later_is_picked_up()
    {
        var late = Path.Combine(_dir, "usb");
        using var w = Watch(new WatchFolderRule { Folder = late });
        Directory.CreateDirectory(late);
        await Task.Delay(1000); // yeniden deneme aralığı 200 ms
        await File.WriteAllTextAsync(Path.Combine(late, "a.mkv"), "veri");
        await Until(() => _seen.Contains("a.mkv"));
    }

    [Fact]
    public async Task Rule_removed_while_the_file_is_still_settling_reports_nothing()
    {
        using var w = Watch(new WatchFolderRule { Folder = _dir });
        await File.WriteAllTextAsync(Path.Combine(_dir, "geç.mp4"), "veri");
        await Task.Delay(300);
        w.Apply([]);
        await Task.Delay(3000);
        Assert.Empty(_seen);
    }
}
