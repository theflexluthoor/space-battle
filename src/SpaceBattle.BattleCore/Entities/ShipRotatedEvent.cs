using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.BattleCore.Entities;

/// <summary>
/// Domain event recorded when a space ship changes its discrete heading (Flow 3.3).
/// </summary>
public sealed record ShipRotatedEvent : IDomainEvent
{
    public ShipRotatedEvent(
        Guid eventId,
        DateTimeOffset occurredAtUtc,
        ShipId shipId,
        FleetId fleetId,
        DiscreteAngle previousHeading,
        DiscreteAngle currentHeading,
        RotationDirection direction,
        int steps)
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
        PreviousHeading = previousHeading;
        CurrentHeading = currentHeading;
        Direction = direction;
        Steps = steps;
    }

    public Guid EventId { get; }

    public DateTimeOffset OccurredAtUtc { get; }

    public ShipId ShipId { get; }

    public FleetId FleetId { get; }

    public DiscreteAngle PreviousHeading { get; }

    public DiscreteAngle CurrentHeading { get; }

    public RotationDirection Direction { get; }

    public int Steps { get; }
}
