using SpaceBattle.Contracts.Events;

namespace SpaceBattle.Tournament.Leaderboard;

/// <summary>
/// Thread-safe in-memory sink recording published leaderboard domain events.
/// </summary>
public sealed class InMemoryLeaderboardEventSink : ILeaderboardEventSink
{
    private readonly Lock _syncLock = new();
    private readonly List<IDomainEvent> _publishedEvents = [];

    public IReadOnlyList<IDomainEvent> PublishedEvents
    {
        get
        {
            using (_syncLock.EnterScope())
            {
                return Array.AsReadOnly(_publishedEvents.ToArray());
            }
        }
    }

    public void Publish(IDomainEvent domainEvent)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);

        using (_syncLock.EnterScope())
        {
            _publishedEvents.Add(domainEvent);
        }
    }
}
