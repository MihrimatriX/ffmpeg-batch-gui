using System.Collections.Concurrent;
using FFmpegBatchGui.Core.Models;
using FFmpegBatchGui.Core.Probing;

namespace FFmpegBatchGui.Core.Queue;

/// <summary>
/// İzlenen klasörlere düşen yeni videoları bildirir. Dosya hâlâ kopyalanıyorsa (boyut değişiyorsa
/// ya da başka süreç kilitliyse) boyutu belirli süre sabit kalana kadar bekler.
/// </summary>
public sealed class WatchFolderService : IDisposable
{
    private readonly List<FileSystemWatcher> _watchers = [];
    private readonly ConcurrentDictionary<string, byte> _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly TimeSpan _stableFor;

    /// <summary>(dosya yolu, kural)</summary>
    public event Action<string, WatchFolderRule>? FileReady;

    public WatchFolderService(TimeSpan? stableFor = null) => _stableFor = stableFor ?? TimeSpan.FromSeconds(5);

    public void Apply(IEnumerable<WatchFolderRule> rules)
    {
        Stop();
        foreach (var rule in rules.Where(r => r.Enabled && Directory.Exists(r.Folder)))
        {
            var w = new FileSystemWatcher(rule.Folder)
            {
                IncludeSubdirectories = rule.IncludeSubfolders,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite,
                InternalBufferSize = 64 * 1024
            };
            w.Created += (_, e) => OnCandidate(e.FullPath, rule);
            w.Renamed += (_, e) => OnCandidate(e.FullPath, rule);
            w.EnableRaisingEvents = true;
            _watchers.Add(w);
        }
    }

    private void OnCandidate(string path, WatchFolderRule rule)
    {
        if (!MediaProbe.IsMediaFile(path) || path.Contains(".part.", StringComparison.OrdinalIgnoreCase)) return;
        if (!_pending.TryAdd(path, 0)) return;
        _ = Task.Run(async () =>
        {
            try
            {
                if (await WaitUntilStableAsync(path).ConfigureAwait(false)) FileReady?.Invoke(path, rule);
            }
            finally { _pending.TryRemove(path, out _); }
        });
    }

    private async Task<bool> WaitUntilStableAsync(string path)
    {
        long last = -1;
        var stableSince = DateTime.UtcNow;
        var deadline = DateTime.UtcNow.AddHours(6);
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(1000).ConfigureAwait(false);
            if (!File.Exists(path)) return false;
            long size;
            try { size = new FileInfo(path).Length; } catch (IOException) { continue; }
            if (size != last) { last = size; stableSince = DateTime.UtcNow; continue; }
            if (DateTime.UtcNow - stableSince < _stableFor) continue;
            try
            {
                using var _ = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                return size > 0;
            }
            catch (IOException) { stableSince = DateTime.UtcNow; } // hâlâ yazılıyor
        }
        return false;
    }

    public void Stop()
    {
        foreach (var w in _watchers) w.Dispose();
        _watchers.Clear();
    }

    public void Dispose() => Stop();
}
