using System.Diagnostics.CodeAnalysis;

namespace SpaceBattle.BattleCore.Execution;

/// <summary>
/// Narrow write-only ISP queue interface used by endpoints and message producers (LEC05).
/// </summary>
/// <typeparam name="TMessage">Type of queued message.</typeparam>
public interface IMessageQueueWriter<in TMessage>
{
    int Count { get; }

    int Capacity { get; }

    bool TryEnqueue(TMessage message);
}

/// <summary>
/// Narrow read-only ISP queue interface used by worker threads and schedulers (LEC05).
/// </summary>
/// <typeparam name="TMessage">Type of queued message.</typeparam>
public interface IMessageQueueReader<TMessage>
{
    int Count { get; }

    bool TryDequeue([MaybeNullWhen(false)] out TMessage message);

    IReadOnlyList<TMessage> DrainAll();
}

/// <summary>
/// Single-threaded non-synchronized bounded mailbox backed by a plain <see cref="Queue{T}"/>.
/// Used exclusively inside a thread-confined game actor or worker-local relay buffer (zero OS lock overhead).
/// </summary>
/// <typeparam name="TMessage">Type of queued message.</typeparam>
public sealed class SingleThreadMailbox<TMessage>
    : IMessageQueueWriter<TMessage>, IMessageQueueReader<TMessage>
{
    private readonly Queue<TMessage> _queue = [];

    public SingleThreadMailbox(int capacity = int.MaxValue)
    {
        if (capacity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity), capacity, "Queue capacity must be strictly positive.");
        }

        Capacity = capacity;
    }

    public int Count => _queue.Count;

    public int Capacity { get; }

    public bool TryEnqueue(TMessage message)
    {
        if (message is null)
        {
            throw new ArgumentNullException(nameof(message));
        }

        if (_queue.Count >= Capacity)
        {
            return false;
        }

        _queue.Enqueue(message);
        return true;
    }

    public bool TryDequeue([MaybeNullWhen(false)] out TMessage message)
    {
        return _queue.TryDequeue(out message);
    }

    public IReadOnlyList<TMessage> DrainAll()
    {
        if (_queue.Count == 0)
        {
            return Array.AsReadOnly(Array.Empty<TMessage>());
        }

        TMessage[] items = _queue.ToArray();
        _queue.Clear();
        return Array.AsReadOnly(items);
    }

    public IReadOnlyList<TMessage> Snapshot()
    {
        return Array.AsReadOnly(_queue.ToArray());
    }
}
