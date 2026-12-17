using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.Tournament.Persistence;

/// <summary>
/// Port for tracking processed battle sessions to enforce idempotent rating updates (Flow 5.1).
/// </summary>
public interface IProcessedSessionStore
{
    bool HasProcessed(SessionId sessionId);

    bool TryMarkProcessed(SessionId sessionId, DateTimeOffset processedAtUtc);

    IReadOnlyList<SessionId> GetProcessedSessionIds();
}
