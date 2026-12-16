using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.BattleCore.Entities;

/// <summary>
/// Domain event recorded when a space ship's hull reaches zero and it is destroyed (Flow 3.5).
/// </summary>
public sealed record ShipDestroyedEvent : IDomainEvent
{
    public ShipDestroyedEvent(
        Guid eventId,
        DateTimeOffset occurredAtUtc,
        ShipId shipId,
        FleetId fleetId,
        Vector2D position)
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
        ShipId = shipId;
        FleetId = fleetId;
        Position = position;
    }

    public Guid EventId { get; }

    public DateTimeOffset OccurredAtUtc { get; }

    public ShipId ShipId { get; }

    public FleetId FleetId { get; }

    public Vector2D Position { get; }
}
