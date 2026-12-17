using System.Diagnostics.CodeAnalysis;

namespace SpaceBattle.BattleCore.Execution;

/// <summary>
/// Thread-safe bounded input mailbox for a <see cref="BattleWorker"/> implementing separated ISP writer and reader ports.
/// Uses <see cref="Monitor.Wait(object, TimeSpan)"/> and <see cref="Monitor.Pulse(object)"/> for race-free waking,
/// zero stale semaphore permits, and non-blocking overflow detection.
/// </summary>
/// <typeparam name="TMessage">Type of queued worker task.</typeparam>
public sealed class WorkerMailbox<TMessage>
    : IMessageQueueWriter<TMessage>, IMessageQueueReader<TMessage>
{
    private readonly object _syncRoot = new();
    private readonly Queue<TMessage> _queue = [];
    private bool _isCompleted;

    public WorkerMailbox(int capacity = 4096)
    {
        if (capacity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity), capacity, "Queue capacity must be strictly positive.");
        }

        Capacity = capacity;
    }

    public int Capacity { get; }

    public int Count
    {
        get
        {
            lock (_syncRoot)
            {
                return _queue.Count;
            }
        }
    }

    public bool IsAddingCompleted
    {
        get
        {
            lock (_syncRoot)
            {
                return _isCompleted;
            }
        }
    }

    public bool TryEnqueue(TMessage message)
    {
        if (message is null)
        {
            throw new ArgumentNullException(nameof(message));
        }

        lock (_syncRoot)
        {
            if (_isCompleted || _queue.Count >= Capacity)
            {
                return false;
            }

            _queue.Enqueue(message);
            Monitor.Pulse(_syncRoot);
            return true;
        }
    }

    public bool TryDequeue([MaybeNullWhen(false)] out TMessage message)
    {
        lock (_syncRoot)
        {
            return _queue.TryDequeue(out message);
        }
    }

    public bool TryDequeueWaiting(TimeSpan timeout, [MaybeNullWhen(false)] out TMessage message)
    {
        if (timeout < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout), timeout, "Timeout cannot be negative.");
        }

        lock (_syncRoot)
        {
            if (_queue.TryDequeue(out message))
            {
                return true;
            }

            if (_isCompleted)
            {
                return false;
            }

            _ = Monitor.Wait(_syncRoot, timeout);
            return _queue.TryDequeue(out message);
        }
    }

    public IReadOnlyList<TMessage> DrainAll()
    {
        lock (_syncRoot)
        {
            if (_queue.Count == 0)
            {
                return Array.AsReadOnly(Array.Empty<TMessage>());
            }

            TMessage[] items = _queue.ToArray();
            _queue.Clear();
            return Array.AsReadOnly(items);
        }
    }

    public void CompleteAdding()
    {
        lock (_syncRoot)
        {
            _isCompleted = true;
            Monitor.PulseAll(_syncRoot);
        }
    }
}
