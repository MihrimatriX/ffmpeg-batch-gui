using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FFmpegBatchGui.Core.Processes;

/// <summary>
/// Uygulamanın tek kopya çalışması. İlk açılan kopya "sahip" olur ve adlandırılmış bir kanalı dinler; sonradan
/// açılan kopyalar komut satırındaki dosyalarını ona yollayıp kapanır. Dosya Gezgini'nde birkaç dosya seçilip
/// "FFmpeg Batch GUI ile dönüştür" denince Windows her dosya için ayrı bir süreç başlatır; hepsi bu yolla tek
/// pencerenin kuyruğunda toplanır.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    /// <summary>Bir iletinin en büyük boyutu. Yüzlerce uzun yol sığar; bozuk bir gönderici belleği dolduramaz.</summary>
    private const int MaxMessageBytes = 4 * 1024 * 1024;
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(10);

    private readonly string _pipeName;
    private readonly Mutex? _mutex;
    private readonly CancellationTokenSource _stop = new();
    private Task? _listener;
    private bool _disposed;

    /// <summary>
    /// Kilit adı oturuma özeldir ("Local\"); kanal adlarıysa bilgisayarın tamamında ortaktır, bu yüzden kanal adına
    /// kullanıcıdan türetilen bir ek gelir. Kanal ayrıca yalnızca aynı kullanıcıya açılır.
    /// </summary>
    public SingleInstance(string name, string? user = null)
    {
        _pipeName = name + "-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(user ?? Environment.UserName)), 0, 8);
        // Kilit alınmaz, yalnızca var edilir: "ilk ben mi oluşturdum" sorusu yeter. Böylece hangi iş parçacığının
        // bırakacağı ya da çöken kopyanın geride "terk edilmiş" kilit bırakması dert olmaz.
        _mutex = new Mutex(initiallyOwned: false, @"Local\" + name, out var created);
        IsOwner = created;
        if (!created)
        {
            _mutex.Dispose();
            _mutex = null;
        }
    }

    /// <summary>Bu kopya ilk açılan mı.</summary>
    public bool IsOwner { get; }

    /// <summary>
    /// Başka bir kopyadan dosya ve klasör yolları geldi (liste boşsa yalnızca "pencereni göster" demektir).
    /// Arka plan iş parçacığından çağrılır.
    /// </summary>
    public event Action<IReadOnlyList<string>>? Received;

    /// <summary>Sahip olan kopya öteki kopyaları dinlemeye başlar.</summary>
    public void Listen()
    {
        if (!IsOwner || _listener is not null) return;
        _listener = Task.Run(() => ListenAsync(_stop.Token));
    }

    private async Task ListenAsync(CancellationToken ct)
    {
        NamedPipeServerStream? next = null;
        try
        {
            next = await OpenAsync(ct).ConfigureAwait(false);
            while (true)
            {
                var current = next;
                next = null;
                try
                {
                    await current.WaitForConnectionAsync(ct).ConfigureAwait(false);
                    // Sıradaki bağlantının ucu, bu bağlantı kapanmadan önce açılır: kanal bir an bile sahipsiz
                    // kalmaz. Yoksa aynı anda başlayan kopyaların sırada bekleyen iletileri düşebilir.
                    next = await OpenAsync(ct).ConfigureAwait(false);

                    // Yarıda kalan bir gönderici dinlemeyi sonsuza dek tutamasın.
                    using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    limit.CancelAfter(ReadTimeout);
                    if (await ReadAsync(current, limit.Token).ConfigureAwait(false) is { } paths) Received?.Invoke(paths);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested
                                           && ex is IOException or OperationCanceledException or UnauthorizedAccessException or JsonException)
                {
                    // Kopan bağlantı, zaman aşımı ya da bozuk ileti: o gönderici atlanır, dinleme sürer.
                }
                finally
                {
                    await current.DisposeAsync().ConfigureAwait(false);
                }
                next ??= await OpenAsync(ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (next is not null) await next.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Kanalın yeni bir ucunu açar. Açılamıyorsa (ad geçici olarak meşgul) aralıklarla yeniden dener.</summary>
    private async Task<NamedPipeServerStream> OpenAsync(CancellationToken ct)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                return new NamedPipeServerStream(_pipeName, PipeDirection.In, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(500, ct).ConfigureAwait(false);
            }
        }
    }

    private static async Task<IReadOnlyList<string>?> ReadAsync(Stream pipe, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await pipe.ReadAsync(chunk, ct).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > MaxMessageBytes) return null;
            buffer.Write(chunk, 0, read);
        }
        if (buffer.Length == 0) return null;    // hiçbir şey yollamadan kapanan bağlantı
        var paths = JsonSerializer.Deserialize<string[]>(buffer.ToArray());
        return paths?.Where(p => !string.IsNullOrWhiteSpace(p)).ToArray();
    }

    /// <summary>
    /// Yolları sahip olan kopyaya yollar. Sahip henüz dinlemeye başlamadıysa (ikisi aynı anda açıldıysa) verilen
    /// süre kadar beklenir. Ulaşılamazsa false döner; çağıran o zaman kendisi açılabilir.
    /// </summary>
    public async Task<bool> SendAsync(IReadOnlyList<string> paths, TimeSpan timeout, CancellationToken ct = default)
    {
        try
        {
            await using var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.Out, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(timeout, ct).ConfigureAwait(false);
            await pipe.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(paths), ct).ConfigureAwait(false);
            await pipe.FlushAsync(ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stop.Cancel();
        try { _listener?.Wait(TimeSpan.FromSeconds(2)); }
        catch (AggregateException) { }
        _mutex?.Dispose();
        _stop.Dispose();
    }
}
