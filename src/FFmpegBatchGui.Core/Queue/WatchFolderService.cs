using System.Collections.Concurrent;
using FFmpegBatchGui.Core.Models;
using FFmpegBatchGui.Core.Probing;

namespace FFmpegBatchGui.Core.Queue;

/// <summary>
/// İzlenen klasörlere düşen yeni videoları bildirir. Dosya hâlâ kopyalanıyorsa (boyut değişiyorsa
/// ya da başka süreç kilitliyse) boyutu belirli süre sabit kalana kadar bekler. Klasöre ulaşılamıyorsa
/// (takılı olmayan disk, kopan ağ) aralıklarla yeniden denenir.
/// </summary>
public sealed class WatchFolderService : IDisposable
{
    private readonly object _lock = new();
    private readonly List<FileSystemWatcher> _watchers = [];
    private readonly ConcurrentDictionary<string, byte> _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly TimeSpan _stableFor;
    private readonly TimeSpan _retryAfter;
    private readonly Func<string, bool> _ignore;
    private HashSet<WatchFolderRule> _rules = [];
    private CancellationTokenSource _stop = new();

    /// <summary>(dosya yolu, kural)</summary>
    public event Action<string, WatchFolderRule>? FileReady;

    /// <param name="ignore">
    /// Bildirilmeyecek dosyalar: uygulamanın kendi yazdıkları (bkz. <see cref="BatchEngine.IsOwnFile"/>). Çıktı çoğunlukla
    /// izlenen klasörün içine düşer; elenmezse yeniden dönüştürülür, onun çıktısı da, böylece sonsuza dek sürer.
    /// </param>
    /// <param name="retryAfter">Ulaşılamayan klasörün ne sıklıkla yeniden deneneceği (varsayılan 30 sn).</param>
    public WatchFolderService(TimeSpan? stableFor = null, Func<string, bool>? ignore = null, TimeSpan? retryAfter = null)
    {
        _stableFor = stableFor ?? TimeSpan.FromSeconds(5);
        _ignore = ignore ?? (_ => false);
        _retryAfter = retryAfter ?? TimeSpan.FromSeconds(30);
    }

    public void Apply(IEnumerable<WatchFolderRule> rules)
    {
        Stop();
        CancellationToken ct;
        List<WatchFolderRule> active;
        lock (_lock)
        {
            _rules = rules.Where(r => r.Enabled && !string.IsNullOrWhiteSpace(r.Folder)).ToHashSet();
            active = [.. _rules];
            _stop = new CancellationTokenSource();
            ct = _stop.Token;
        }
        foreach (var rule in active)
            if (!TryWatch(rule, ct)) _ = RetryAsync(rule, ct);
    }

    private bool TryWatch(WatchFolderRule rule, CancellationToken ct)
    {
        FileSystemWatcher? w = null;
        try
        {
            if (!Directory.Exists(rule.Folder)) return false;
            w = new FileSystemWatcher(rule.Folder)
            {
                IncludeSubdirectories = rule.IncludeSubfolders,
                // Yalnızca ad olayları: boyut ve yazma olayları kullanılmaz, büyük kopyalamada tamponu taşırırdı.
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName,
                InternalBufferSize = 64 * 1024
            };
            w.Created += (_, e) =>
            {
                if (rule.IncludeSubfolders && Directory.Exists(e.FullPath)) OnFolder(e.FullPath, rule);
                else OnCandidate(e.FullPath, rule);
            };
            w.Renamed += (_, e) => OnCandidate(e.FullPath, rule);
            w.Error += (s, e) =>
            {
                // Tampon taştı ya da klasöre erişim koptu: bu izleyici artık güvenilmez, yenisi kurulur.
                var broken = (FileSystemWatcher)s!;
                lock (_lock) if (!_watchers.Remove(broken)) return;
                broken.Dispose();
                if (!TryWatch(rule, ct)) _ = RetryAsync(rule, ct);
            };
            lock (_lock)
            {
                if (ct.IsCancellationRequested) { w.Dispose(); return true; }
                _watchers.Add(w);
            }
            w.EnableRaisingEvents = true;
            return true;
        }
        catch (ObjectDisposedException) { return true; } // bu sırada ayarlar değişti; yeni kurallar kendi izleyicisini kurar
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            if (w is not null)
            {
                lock (_lock) _watchers.Remove(w);
                w.Dispose();
            }
            return false;
        }
    }

    private async Task RetryAsync(WatchFolderRule rule, CancellationToken ct)
    {
        try
        {
            do await Task.Delay(_retryAfter, ct).ConfigureAwait(false);
            while (!TryWatch(rule, ct));
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>
    /// Aynı diskteki bir klasör izlenen klasöre taşınınca Windows içindeki dosyaları tek tek bildirmez; klasör taranır.
    /// (Kopyalamada dosyaların kendi olayları da gelir; aynı dosya iki kez işlenmez.)
    /// </summary>
    private void OnFolder(string folder, WatchFolderRule rule)
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
                OnCandidate(file, rule);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private void OnCandidate(string path, WatchFolderRule rule)
    {
        if (!MediaProbe.IsMediaFile(path) || path.Contains(".part.", StringComparison.OrdinalIgnoreCase)) return;
        if (!_pending.TryAdd(path, 0)) return;
        _ = Task.Run(async () =>
        {
            try
            {
                if (await WaitUntilStableAsync(path).ConfigureAwait(false) && IsActive(rule) && !_ignore(path))
                    FileReady?.Invoke(path, rule);
            }
            finally { _pending.TryRemove(path, out _); }
        });
    }

    /// <summary>Dosya beklenirken kural kaldırılmış ya da kapatılmış olabilir.</summary>
    private bool IsActive(WatchFolderRule rule)
    {
        lock (_lock) return _rules.Contains(rule);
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
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { stableSince = DateTime.UtcNow; } // hâlâ yazılıyor
        }
        return false;
    }

    public void Stop()
    {
        List<FileSystemWatcher> old;
        lock (_lock)
        {
            _stop.Cancel();
            _rules = [];
            old = [.. _watchers];
            _watchers.Clear();
        }
        // Kilit dışında: Dispose, o anda süren bir olayın bitmesini bekleyebilir.
        foreach (var w in old) w.Dispose();
    }

    public void Dispose() => Stop();
}
