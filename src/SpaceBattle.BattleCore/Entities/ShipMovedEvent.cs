using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.BattleCore.Entities;

/// <summary>
/// Domain event recorded when a space ship completes a straight movement step (Flow 3.2).
/// </summary>
public sealed record ShipMovedEvent : IDomainEvent
{
    public ShipMovedEvent(
        Guid eventId,
        DateTimeOffset occurredAtUtc,
        ShipId shipId,
        FleetId fleetId,
        Vector2D previousPosition,
        Vector2D currentPosition)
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
        PreviousPosition = previousPosition;
        CurrentPosition = currentPosition;
    }

    public Guid EventId { get; }

    public DateTimeOffset OccurredAtUtc { get; }

    public ShipId ShipId { get; }

    public FleetId FleetId { get; }

    public Vector2D PreviousPosition { get; }

    public Vector2D CurrentPosition { get; }
}
