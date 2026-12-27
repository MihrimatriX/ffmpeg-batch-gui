namespace FFmpegBatchGui.Core.Presets;

/// <summary>
/// Sık değişen bir kaydı en çok saniyede bir kez yazar. Yüzlerce küçük iş art arda bitince dosya her seferinde baştan
/// yazılmaz; bekleyen değişiklik kapanışta (<see cref="Dispose"/>) kaybolmaz.
/// </summary>
internal sealed class DelayedSave : IDisposable
{
    private static readonly TimeSpan Delay = TimeSpan.FromSeconds(1);
    private readonly object _writing = new();
    private readonly Action _save;
    private readonly Timer _timer;
    private int _pending;

    public DelayedSave(Action save)
    {
        _save = save;
        _timer = new Timer(_ => Flush());
    }

    /// <summary>Kaydedilecek bir değişiklik var. Kaydı koruyan kilidin dışında çağrılmalıdır.</summary>
    public void Request()
    {
        if (Interlocked.Exchange(ref _pending, 1) == 1) return;
        bool scheduled;
        try { scheduled = _timer.Change(Delay, Timeout.InfiniteTimeSpan); }
        catch (ObjectDisposedException) { scheduled = false; }
        if (!scheduled) Flush();    // kapanıştan sonra gelen değişiklik bekletilmez
    }

    private void Flush()
    {
        lock (_writing)
        {
            if (Interlocked.Exchange(ref _pending, 0) == 0) return;
            // Bellek yazılamadı diye iş başarısız sayılmamalı (disk dolu, dosya kilitli)
            try { _save(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    public void Dispose()
    {
        _timer.Dispose();
        Flush();
    }
}
