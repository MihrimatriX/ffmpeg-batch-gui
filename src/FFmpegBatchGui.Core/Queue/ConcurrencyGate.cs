namespace FFmpegBatchGui.Core.Queue;

/// <summary>
/// Çalışırken sınırı değiştirilebilen, öncelikli semafor. SemaphoreSlim'in sayısı azaltılamadığı için
/// paralel iş sayısını kuyruk çalışırken düşürmek (alttaki −/+ düğmeleri) bununla mümkün olur.
/// Bekleyenler arasından sıradaki, öncelik değeri en küçük olandır; öncelik her boşalan yerde yeniden
/// okunur, böylece kullanıcı kuyruk çalışırken sırayı değiştirebilir.
/// </summary>
public sealed class ConcurrencyGate(int limit)
{
    private sealed class Waiter(Func<double>? priority, long sequence)
    {
        public TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Func<double>? Priority { get; } = priority;
        public long Sequence { get; } = sequence;
        public CancellationTokenRegistration Registration { get; set; }
    }

    private readonly object _lock = new();
    private readonly List<Waiter> _waiters = [];
    private int _limit = Math.Max(1, limit);
    private int _active;
    private long _sequence;

    public int Limit
    {
        get { lock (_lock) return _limit; }
        set
        {
            lock (_lock)
            {
                _limit = Math.Max(1, value);
                Pump();
            }
        }
    }

    public int Active { get { lock (_lock) return _active; } }
    public int Waiting { get { lock (_lock) return _waiters.Count; } }

    /// <param name="priority">Küçük değer önce girer. Eşitlikte ilk gelen kazanır. null = en sona.</param>
    public Task WaitAsync(CancellationToken ct, Func<double>? priority = null)
    {
        if (ct.IsCancellationRequested) return Task.FromCanceled(ct);
        Waiter waiter;
        lock (_lock)
        {
            if (_active < _limit && _waiters.Count == 0)
            {
                _active++;
                return Task.CompletedTask;
            }
            waiter = new Waiter(priority, _sequence++);
            _waiters.Add(waiter);
        }

        // Kayıt kilidin dışında yapılır: belirteç o anda iptal edildiyse geri çağrı hemen (ve kilidi alarak) çalışır.
        waiter.Registration = ct.Register(() =>
        {
            bool removed;
            lock (_lock) removed = _waiters.Remove(waiter);
            if (removed) waiter.Completion.TrySetCanceled(ct);
        });
        return waiter.Completion.Task;
    }

    public void Release()
    {
        lock (_lock)
        {
            _active = Math.Max(0, _active - 1);
            Pump();
        }
    }

    private void Pump()
    {
        while (_active < _limit && _waiters.Count > 0)
        {
            var best = 0;
            var bestPriority = PriorityOf(_waiters[0]);
            for (var i = 1; i < _waiters.Count; i++)
            {
                var p = PriorityOf(_waiters[i]);
                if (p < bestPriority || (p == bestPriority && _waiters[i].Sequence < _waiters[best].Sequence))
                {
                    best = i;
                    bestPriority = p;
                }
            }
            var next = _waiters[best];
            _waiters.RemoveAt(best);
            _active++;
            // Dispose değil Unregister: Dispose, o an çalışan iptal geri çağrısını bekler ve o da bu kilidi bekler.
            next.Registration.Unregister();
            next.Completion.TrySetResult();
        }
    }

    private static double PriorityOf(Waiter w)
    {
        try { return w.Priority?.Invoke() ?? double.MaxValue; }
        catch { return double.MaxValue; }
    }
}
