using System.Collections.Concurrent;

using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.Tournament.Persistence;

/// <summary>
/// Thread-safe in-memory idempotency store recording processed battle <see cref="SessionId"/> values.
/// </summary>
public sealed class InMemoryProcessedSessionStore : IProcessedSessionStore
{
    private readonly ConcurrentDictionary<SessionId, DateTimeOffset> _processedSessions = new();

    public bool HasProcessed(SessionId sessionId)
    {
        if (sessionId.IsEmpty)
        {
            throw new ArgumentException("SessionId cannot be empty.", nameof(sessionId));
        }

        return _processedSessions.ContainsKey(sessionId);
    }

    public bool TryMarkProcessed(SessionId sessionId, DateTimeOffset processedAtUtc)
    {
        if (sessionId.IsEmpty)
        {
            throw new ArgumentException("SessionId cannot be empty.", nameof(sessionId));
        }

        if (processedAtUtc == default)
        {
            throw new ArgumentException("ProcessedAtUtc cannot be default.", nameof(processedAtUtc));
        }

        return _processedSessions.TryAdd(sessionId, processedAtUtc.ToUniversalTime());
    }

    public IReadOnlyList<SessionId> GetProcessedSessionIds()
    {
        SessionId[] ordered = _processedSessions.Keys
            .OrderBy(static sessionId => sessionId)
            .ToArray();
        return Array.AsReadOnly(ordered);
    }
}
