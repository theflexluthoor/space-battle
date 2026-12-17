using SpaceBattle.Contracts.Events;

namespace SpaceBattle.Tournament.Leaderboard;

/// <summary>
/// External sink port for publishing leaderboard domain events strictly outside synchronization locks (HS-11).
/// </summary>
public interface ILeaderboardEventSink
{
    void Publish(IDomainEvent domainEvent);
}
