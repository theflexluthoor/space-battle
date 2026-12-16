using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.BattleCore.Entities;

/// <summary>
/// Domain event recorded when all ships in a fleet have been destroyed (Flow 3.6).
/// </summary>
public sealed record FleetDestroyedEvent : IDomainEvent
{
    public FleetDestroyedEvent(
        Guid eventId,
        DateTimeOffset occurredAtUtc,
        FleetId fleetId,
        PlayerId playerId)
    {
        if (eventId == Guid.Empty)
        {
            throw new ArgumentException("EventId cannot be empty.", nameof(eventId));
        }

        if (occurredAtUtc == default)
        {
            throw new ArgumentException("OccurredAtUtc cannot be default.", nameof(occurredAtUtc));
        }

        EventId = eventId;
        OccurredAtUtc = occurredAtUtc.ToUniversalTime();
        FleetId = fleetId;
        PlayerId = playerId;
    }

    public Guid EventId { get; }

    public DateTimeOffset OccurredAtUtc { get; }

    public FleetId FleetId { get; }

    public PlayerId PlayerId { get; }
}
