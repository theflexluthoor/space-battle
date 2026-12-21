using System.Diagnostics.CodeAnalysis;

using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.BattleCore.Execution;

/// <summary>
/// Single-threaded cooperative scheduler inside a <see cref="BattleWorker"/> (LEC04, LEC05, PRAC05).
/// Separates active games (non-empty message queues) from waiting idle games, enforces per-quantum message budgets,
/// and evicts orphaned games exceeding <see cref="OrphanIdleTimeout"/>.
/// </summary>
public sealed class WorkerScheduler
{
    private readonly Dictionary<SessionId, GameActor> _allGames = [];
    private readonly Queue<GameActor> _activeQueue = [];
    private readonly HashSet<SessionId> _activeSet = [];
    private readonly HashSet<SessionId> _queuedActiveIds = [];
    private readonly Dictionary<SessionId, GameActor> _waitingGames = [];

    public WorkerScheduler(int maxMessagesPerQuantum, TimeSpan orphanIdleTimeout)
    {
        if (maxMessagesPerQuantum <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxMessagesPerQuantum),
                maxMessagesPerQuantum,
                "MaxMessagesPerQuantum must be strictly positive.");
        }

        if (orphanIdleTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(orphanIdleTimeout),
                orphanIdleTimeout,
                "OrphanIdleTimeout must be strictly positive.");
        }

        MaxMessagesPerQuantum = maxMessagesPerQuantum;
        OrphanIdleTimeout = orphanIdleTimeout;
    }

    public int MaxMessagesPerQuantum { get; }

    public TimeSpan OrphanIdleTimeout { get; }

    public int TotalGameCount => _allGames.Count;

    public int ActiveGameCount => _activeSet.Count;

    public int WaitingGameCount => _waitingGames.Count;

    public void RegisterGame(GameActor actor)
    {
        ArgumentNullException.ThrowIfNull(actor);

        if (!_allGames.TryAdd(actor.SessionId, actor))
        {
            throw new InvalidOperationException($"Game '{actor.SessionId}' is already registered in this scheduler.");
        }

        if (actor.HasPendingMessages)
        {
            _ = _activeSet.Add(actor.SessionId);
            EnqueueActiveUnique(actor);
        }
        else
        {
            _waitingGames[actor.SessionId] = actor;
        }
    }

    public bool TryGetGame(SessionId sessionId, [NotNullWhen(true)] out GameActor? actor)
    {
        return _allGames.TryGetValue(sessionId, out actor);
    }

    public bool TryRemoveGame(SessionId sessionId, [NotNullWhen(true)] out GameActor? actor)
    {
        if (!_allGames.Remove(sessionId, out actor))
        {
            return false;
        }

        _ = _waitingGames.Remove(sessionId);
        _ = _activeSet.Remove(sessionId);
        return true;
    }

    public void NotifyMessageEnqueued(GameActor actor)
    {
        ArgumentNullException.ThrowIfNull(actor);

        if (!_allGames.ContainsKey(actor.SessionId))
        {
            return;
        }

        if (_waitingGames.Remove(actor.SessionId))
        {
            _ = _activeSet.Add(actor.SessionId);
            EnqueueActiveUnique(actor);
        }
    }

    public bool RunOneQuantum(DateTimeOffset nowUtc)
    {
        while (_activeQueue.TryDequeue(out GameActor? actor))
        {
            _ = _queuedActiveIds.Remove(actor.SessionId);

            if (!_allGames.ContainsKey(actor.SessionId))
            {
                continue;
            }

            try
            {
                _ = actor.ProcessMessageQuantum(MaxMessagesPerQuantum, nowUtc);
            }
            finally
            {
                if (actor.HasPendingMessages)
                {
                    EnqueueActiveUnique(actor);
                }
                else
                {
                    _ = _activeSet.Remove(actor.SessionId);
                    _waitingGames[actor.SessionId] = actor;
                }
            }

            return true;
        }

        return false;
    }

    private void EnqueueActiveUnique(GameActor actor)
    {
        if (_queuedActiveIds.Add(actor.SessionId))
        {
            _activeQueue.Enqueue(actor);
        }
    }

    public IReadOnlyList<SessionId> SweepOrphanedGames(DateTimeOffset nowUtc)
    {
        if (_waitingGames.Count == 0)
        {
            return Array.AsReadOnly(Array.Empty<SessionId>());
        }

        DateTimeOffset normalizedNow = nowUtc.ToUniversalTime();
        List<SessionId>? evicted = null;

        foreach (KeyValuePair<SessionId, GameActor> pair in _waitingGames)
        {
            if (normalizedNow - pair.Value.LastActivityUtc >= OrphanIdleTimeout)
            {
                evicted ??= [];
                evicted.Add(pair.Key);
            }
        }

        if (evicted is null)
        {
            return Array.AsReadOnly(Array.Empty<SessionId>());
        }

        evicted.Sort();
        for (int index = 0; index < evicted.Count; index++)
        {
            SessionId sessionId = evicted[index];
            GameActor actor = _waitingGames[sessionId];
            actor.MarkClosed();
            _ = _waitingGames.Remove(sessionId);
            _ = _allGames.Remove(sessionId);
        }

        return Array.AsReadOnly(evicted.ToArray());
    }

    public IReadOnlyList<GameActor> GetAllGamesOrdered()
    {
        GameActor[] ordered = _allGames.Values
            .OrderBy(static actor => actor.SessionId)
            .ToArray();
        return Array.AsReadOnly(ordered);
    }
}
