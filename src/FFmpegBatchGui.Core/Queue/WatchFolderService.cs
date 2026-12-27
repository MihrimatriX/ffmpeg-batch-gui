using System.Collections.Concurrent;
using FFmpegBatchGui.Core.Models;
using FFmpegBatchGui.Core.Output;
using FFmpegBatchGui.Core.Presets;
using FFmpegBatchGui.Core.Probing;

namespace FFmpegBatchGui.Core.Queue;

/// <summary>
/// İzlenen klasörlere düşen yeni videoları bildirir. Dosya hâlâ kopyalanıyorsa (boyut değişiyorsa
/// ya da başka süreç kilitliyse) boyutu belirli süre sabit kalana kadar bekler. Klasöre ulaşılamıyorsa
/// (takılı olmayan disk, kopan ağ) aralıklarla yeniden denenir.
/// <para>
/// Windows yalnızca o an olanları bildirir. Uygulama kapalıyken, disk takılı değilken ya da olay tamponu taşınca gelen
/// dosyalar, izleme her başladığında klasörü önceki halinin kaydıyla (<c>watch-seen.json</c>) karşılaştırarak bulunur.
/// İlk izlemede kayıt yoktur: klasörde o an duran dosyalar bildirilmez, yalnızca kayda geçer.
/// </para>
/// </summary>
public sealed class WatchFolderService : IDisposable
{
    private const string SeenFileName = "watch-seen.json";

    /// <param name="Path">Tam yol.</param>
    private sealed record SeenFile(string Path, long Size, DateTime CreatedUtc);

    private sealed class SavedFolder
    {
        public string RuleId { get; set; } = "";
        public string Folder { get; set; } = "";
        public bool IncludeSubfolders { get; set; }
        public List<SeenFile> Files { get; set; } = [];
    }

    /// <summary>Bir kuralın klasöründe daha önce görülen dosyalar.</summary>
    private sealed class SeenFolder(string folder, bool includeSubfolders)
    {
        public string Folder { get; } = folder;
        public bool IncludeSubfolders { get; } = includeSubfolders;
        /// <summary>Klasörün ilk hali kayda geçti mi? Geçmeden karşılaştırma yapılırsa bütün klasör "yeni" görünür.</summary>
        public bool Ready { get; set; }
        public Dictionary<string, SeenFile> Files { get; } = new(StringComparer.OrdinalIgnoreCase);

        public bool Matches(WatchFolderRule rule) =>
            IncludeSubfolders == rule.IncludeSubfolders && string.Equals(Folder, FullFolder(rule), StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Aynı adla başka bir dosya konduysa ikisi de değişir. Biri aynıysa dosya eskisidir: etiketi düzenlenen videonun
        /// boyutu, FAT diskte yaz saatine geçilince oluşturulma saati değişir.
        /// </summary>
        public bool Knows(SeenFile file) => Files.TryGetValue(file.Path, out var known) && (known.Size == file.Size || known.CreatedUtc == file.CreatedUtc);
    }

    private readonly object _lock = new();
    private readonly List<FileSystemWatcher> _watchers = [];
    private readonly ConcurrentDictionary<string, byte> _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly TimeSpan _stableFor;
    private readonly TimeSpan _retryAfter;
    private readonly Func<string, bool> _ignore;
    private readonly DelayedSave? _save;
    /// <summary>Kural kimliği → görülenler (<see cref="_lock"/> ile korunur).</summary>
    private readonly Dictionary<string, SeenFolder> _seen = [];
    private HashSet<WatchFolderRule> _rules = [];
    private CancellationTokenSource _stop = new();

    /// <summary>(dosya yolu, kural)</summary>
    public event Action<string, WatchFolderRule>? FileReady;

    /// <param name="ignore">
    /// Bildirilmeyecek dosyalar: uygulamanın kendi yazdıkları (bkz. <see cref="BatchEngine.IsOwnFile"/>). Çıktı çoğunlukla
    /// izlenen klasörün içine düşer; elenmezse yeniden dönüştürülür, onun çıktısı da, böylece sonsuza dek sürer.
    /// </param>
    /// <param name="retryAfter">Ulaşılamayan klasörün ne sıklıkla yeniden deneneceği (varsayılan 30 sn).</param>
    /// <param name="store">Görülen dosyaların kaydedildiği yer; verilmezse yalnızca bu oturumda hatırlanır.</param>
    public WatchFolderService(TimeSpan? stableFor = null, Func<string, bool>? ignore = null, TimeSpan? retryAfter = null, JsonStore? store = null)
    {
        _stableFor = stableFor ?? TimeSpan.FromSeconds(5);
        _ignore = ignore ?? (_ => false);
        _retryAfter = retryAfter ?? TimeSpan.FromSeconds(30);
        if (store is null) return;
        foreach (var saved in store.Load(SeenFileName, () => new List<SavedFolder>()))
        {
            if (saved?.RuleId is null || saved.Folder is null) continue;
            var folder = new SeenFolder(saved.Folder, saved.IncludeSubfolders) { Ready = true };
            foreach (var file in saved.Files ?? []) if (file?.Path is not null) folder.Files[file.Path] = file;
            _seen[saved.RuleId] = folder;
        }
        _save = new DelayedSave(() =>
        {
            List<SavedFolder> now;
            lock (_lock)
                now = _seen.Where(p => p.Value.Ready).Select(p => new SavedFolder
                {
                    RuleId = p.Key, Folder = p.Value.Folder, IncludeSubfolders = p.Value.IncludeSubfolders, Files = [.. p.Value.Files.Values]
                }).ToList();
            store.Save(SeenFileName, now);
        });
    }

    public void Apply(IEnumerable<WatchFolderRule> rules)
    {
        Stop();
        CancellationToken ct;
        List<WatchFolderRule> active;
        bool forgotten;
        lock (_lock)
        {
            _rules = rules.Where(r => r.Enabled && !string.IsNullOrWhiteSpace(r.Folder)).ToHashSet();
            active = [.. _rules];
            _stop = new CancellationTokenSource();
            ct = _stop.Token;

            // Kapatılan ya da klasörü değişen kuralın kaydı atılır: yeniden açıldığında arada birikenler topluca
            // kuyruğa girmesin, klasörün o anki hali başlangıç sayılsın.
            var stale = _seen.Keys.Where(id => !active.Any(r => r.Id == id && _seen[id].Matches(r))).ToList();
            foreach (var id in stale) _seen.Remove(id);
            forgotten = stale.Count > 0;
            foreach (var rule in active) _seen.TryAdd(rule.Id, new SeenFolder(FullFolder(rule), rule.IncludeSubfolders));
        }
        if (forgotten) _save?.Request();
        foreach (var rule in active)
            if (!TryWatch(rule, ct)) _ = RetryAsync(rule, ct);
    }

    private bool TryWatch(WatchFolderRule rule, CancellationToken ct)
    {
        FileSystemWatcher? w = null;
        try
        {
            if (!Directory.Exists(rule.Folder)) return false;
            w = new FileSystemWatcher(FullFolder(rule))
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
            // Önce izleme başlar, sonra taranır: arada düşen dosya ikisinden birine mutlaka yakalanır.
            _ = Task.Run(() => Scan(rule, ct), CancellationToken.None);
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

    /// <summary>Klasörü kayıtla karşılaştırır: ilk kezse olduğu gibi kayda geçirir, değilse kayıtta olmayanları bildirir.</summary>
    private void Scan(WatchFolderRule rule, CancellationToken ct)
    {
        try
        {
            // Kayıttan yalnızca tarama başlarken bilinenler düşebilir: büyük klasörde tarama sürerken gelip bildirilen
            // dosya listede yoktur, ama silinmiş değildir.
            List<string> known;
            lock (_lock) known = _seen.TryGetValue(rule.Id, out var before) ? [.. before.Files.Keys] : [];

            var found = new Dictionary<string, SeenFile>(StringComparer.OrdinalIgnoreCase);
            var files = new DirectoryInfo(FullFolder(rule)).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = rule.IncludeSubfolders, IgnoreInaccessible = true });
            foreach (var file in files)
            {
                if (ct.IsCancellationRequested) return;
                if (IsCandidate(file.FullName)) found[file.FullName] = new SeenFile(file.FullName, file.Length, file.CreationTimeUtc);
            }

            List<string> unseen = [];
            lock (_lock)
            {
                if (ct.IsCancellationRequested || !_seen.TryGetValue(rule.Id, out var folder)) return;
                if (folder.Ready)
                {
                    foreach (var gone in known.Where(p => !found.ContainsKey(p))) folder.Files.Remove(gone);
                    unseen = found.Values.Where(f => !folder.Knows(f)).Select(f => f.Path).ToList();
                }
                else
                {
                    // Şu an yazılmakta olan dosya "eskiden beri vardı" sayılmaz; uygulama o bitmeden kapanırsa kaybolurdu.
                    foreach (var file in found.Values) if (!_pending.ContainsKey(file.Path)) folder.Files.TryAdd(file.Path, file);
                    folder.Ready = true;
                }
            }
            _save?.Request();
            foreach (var path in unseen) OnCandidate(path, rule, scanned: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }    // klasöre erişim koptu; izleme yeniden kurulunca yine taranır
    }

    private static string FullFolder(WatchFolderRule rule)
    {
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(rule.Folder)); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException) { return rule.Folder; }
    }

    private static bool IsCandidate(string path) =>
        MediaProbe.IsMediaFile(path) && !path.Contains(".part.", StringComparison.OrdinalIgnoreCase);

    private bool IsSeen(string path, WatchFolderRule rule)
    {
        if (Stamp(path) is not { } file) return false;
        lock (_lock) return _seen.TryGetValue(rule.Id, out var folder) && folder.Knows(file);
    }

    /// <summary>Dosyayı kayda geçirir. İç içe klasörleri izleyen iki kural varsa ikisinde de: aynı dosya bir kez bildirilir.</summary>
    private void MarkSeen(string path)
    {
        if (Stamp(path) is not { } file) return;
        lock (_lock)
            foreach (var folder in _seen.Values)
                if (OutputPathResolver.IsInside(file.Path, folder.Folder)) folder.Files[file.Path] = file;
        _save?.Request();
    }

    private static SeenFile? Stamp(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? new SeenFile(info.FullName, info.Length, info.CreationTimeUtc) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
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

    /// <param name="scanned">Dosya olayla değil taramayla bulundu; o sırada olayı da gelip bildirildiyse yinelenmez.</param>
    private void OnCandidate(string path, WatchFolderRule rule, bool scanned = false)
    {
        if (!IsCandidate(path)) return;
        if (!_pending.TryAdd(path, 0)) return;
        _ = Task.Run(async () =>
        {
            try
            {
                if (!await WaitUntilStableAsync(path).ConfigureAwait(false) || !IsActive(rule)) return;
                if (scanned && IsSeen(path, rule)) return;
                MarkSeen(path);
                if (!_ignore(path)) FileReady?.Invoke(path, rule);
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

    public void Dispose()
    {
        Stop();
        _save?.Dispose();
    }
}
