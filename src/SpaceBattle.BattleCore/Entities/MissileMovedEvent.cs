using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.BattleCore.Entities;

/// <summary>
/// Domain event recorded when an active missile advances along its trajectory (Flow 3.4).
/// </summary>
public sealed record MissileMovedEvent : IDomainEvent
{
    public MissileMovedEvent(
        Guid eventId,
        DateTimeOffset occurredAtUtc,
        MissileId missileId,
        FleetId ownerFleetId,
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
        MissileId = missileId;
        OwnerFleetId = ownerFleetId;
        PreviousPosition = previousPosition;
        CurrentPosition = currentPosition;
    }

    public Guid EventId { get; }

    public DateTimeOffset OccurredAtUtc { get; }

    public MissileId MissileId { get; }

    public FleetId OwnerFleetId { get; }

    public Vector2D PreviousPosition { get; }

    public Vector2D CurrentPosition { get; }
}
