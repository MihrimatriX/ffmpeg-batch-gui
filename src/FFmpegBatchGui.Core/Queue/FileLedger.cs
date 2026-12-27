using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FFmpegBatchGui.Core.Models;
using FFmpegBatchGui.Core.Presets;

namespace FFmpegBatchGui.Core.Queue;

/// <summary>Uygulamanın yazdığı ya da kenara çektiği bir dosya ve o andaki hali.</summary>
public sealed record OwnFile(string Path, long Size, DateTime WrittenUtc);

/// <summary>Kodlanıp (ya da ölçülüp) yeterince küçülmediği görülen bir kaynak.</summary>
/// <param name="Settings">Denenen ayarların özeti (<see cref="FileLedger.Signature"/>).</param>
/// <param name="OutputBytes">Çıktının boyutu; <paramref name="Predicted"/> ise ölçülen örneklerden tahmin.</param>
public sealed record ShrinkAttempt(string Path, long Size, DateTime WrittenUtc, string Settings, long OutputBytes, bool Predicted);

/// <summary>
/// Dosyalar hakkında oturumlar arasında hatırlananlar (<c>files.json</c>): uygulamanın kendi çıktıları ve sakladığı
/// orijinaller, bir de denenip yeterince küçülmeyen kaynaklar. Arşiv günlere yayılarak işlenir; aynı klasör yeniden
/// eklendiğinde bunlar bilinmezse çıktılar yeniden kodlanır, küçülmeyen dosyalar saatlerce boşuna yeniden denenir.
/// <para>Her kayıt dosyanın boyutunu ve yazılma tarihini taşır: dosya değiştiyse kayıt geçersizdir.</para>
/// </summary>
public sealed class FileLedger : IDisposable
{
    /// <summary>Her listede tutulan en çok kayıt; aşılınca en eskiler unutulur.</summary>
    public const int MaxEntries = 20_000;
    private const string FileName = "files.json";

    private sealed class Saved
    {
        public List<OwnFile> Own { get; set; } = [];
        public List<ShrinkAttempt> Attempts { get; set; } = [];
    }

    private readonly object _lock = new();
    private readonly OrderedDictionary<string, OwnFile> _own = new(StringComparer.OrdinalIgnoreCase);
    private readonly OrderedDictionary<string, ShrinkAttempt> _attempts = new(StringComparer.OrdinalIgnoreCase);
    private readonly DelayedSave? _save;

    /// <param name="store">Verilmezse kayıtlar yalnızca bu oturumda, bellekte durur.</param>
    public FileLedger(JsonStore? store = null)
    {
        if (store is null) return;
        var saved = store.Load(FileName, () => new Saved());
        foreach (var f in saved.Own ?? []) if (f?.Path is not null) _own[f.Path] = f;
        foreach (var a in saved.Attempts ?? []) if (a?.Path is not null) _attempts[a.Path] = a;
        _save = new DelayedSave(() =>
        {
            Saved now;
            lock (_lock) now = new Saved { Own = [.. _own.Values], Attempts = [.. _attempts.Values] };
            store.Save(FileName, now);
        });
    }

    /// <summary>
    /// Dosyayı uygulama mı yazdı (çıktı, kenara çekilen orijinal) ve o zamandan beri değişmedi mi? İzlenen klasör
    /// bunları "yeni video" sayarsa her çıktı yeniden dönüştürülür ve döngü hiç bitmez.
    /// </summary>
    public bool IsOwn(string path)
    {
        OwnFile? known;
        lock (_lock) if (!_own.TryGetValue(Path.GetFullPath(path), out known)) return false;
        try { return Stamp(path) is { } now && now.Size == known.Size && now.WrittenUtc == known.WrittenUtc; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
    }

    public void RememberOwn(string? path)
    {
        if (path is null) return;
        try
        {
            if (Stamp(path) is not { } now) return;
            var full = Path.GetFullPath(path);
            lock (_lock) Put(_own, full, new OwnFile(full, now.Size, now.WrittenUtc));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }
        _save?.Request();
    }

    /// <summary>Kaynak bu ayarlarla denendi ve yeterince küçülmedi.</summary>
    public void RememberAttempt(string path, string settings, long outputBytes, bool predicted)
    {
        try
        {
            if (Stamp(path) is not { } now) return;
            var full = Path.GetFullPath(path);
            lock (_lock) Put(_attempts, full, new ShrinkAttempt(full, now.Size, now.WrittenUtc, settings, outputBytes, predicted));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }
        _save?.Request();
    }

    /// <summary>Aynı dosyanın aynı ayarlarla yapılmış önceki denemesi; dosya ya da ayarlar değiştiyse null.</summary>
    public ShrinkAttempt? FindAttempt(string path, string settings)
    {
        ShrinkAttempt? known;
        lock (_lock) if (!_attempts.TryGetValue(Path.GetFullPath(path), out known)) return null;
        if (known.Settings != settings) return null;
        try { return Stamp(path) is { } now && now.Size == known.Size && now.WrittenUtc == known.WrittenUtc ? known : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Sonucu belirleyen her şeyin (ayarlar ve kodlayıcı) kısa özeti.</summary>
    public static string Signature(EncodeSettings settings, string? encoder) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(encoder + "\n" + JsonSerializer.Serialize(settings, Json.Options))), 0, 8);

    private static (long Size, DateTime WrittenUtc)? Stamp(string path)
    {
        var info = new FileInfo(path);
        return info.Exists ? (info.Length, info.LastWriteTimeUtc) : null;
    }

    private static void Put<T>(OrderedDictionary<string, T> table, string key, T value)
    {
        table.Remove(key);      // yeniden yazılan kayıt en yeni sayılsın
        table.Add(key, value);
        while (table.Count > MaxEntries) table.RemoveAt(0);
    }

    public void Dispose() => _save?.Dispose();
}
