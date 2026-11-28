namespace FFmpegBatchGui.Core.Queue;

/// <summary>
/// Çalışırken sınırı değiştirilebilen semafor. SemaphoreSlim'in sayısı azaltılamadığı için
/// paralel iş sayısını kuyruk çalışırken düşürmek (alttaki −/+ düğmeleri) bununla mümkün olur.
/// </summary>
public sealed class ConcurrencyGate(int limit)
{
    private readonly object _lock = new();
    private readonly LinkedList<TaskCompletionSource> _waiters = new();
    private int _limit = Math.Max(1, limit);
    private int _active;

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

    public Task WaitAsync(CancellationToken ct)
    {
        lock (_lock)
        {
            if (_active < _limit && _waiters.Count == 0)
            {
                _active++;
                return Task.CompletedTask;
            }
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var node = _waiters.AddLast(tcs);
            ct.Register(() =>
            {
                lock (_lock)
                {
                    if (node.List is not null)
                    {
                        _waiters.Remove(node);
                        tcs.TrySetCanceled(ct);
                    }
                }
            });
            return tcs.Task;
        }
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
        while (_active < _limit && _waiters.First is { } first)
        {
            _waiters.RemoveFirst();
            _active++;
            first.Value.TrySetResult();
        }
    }
}
