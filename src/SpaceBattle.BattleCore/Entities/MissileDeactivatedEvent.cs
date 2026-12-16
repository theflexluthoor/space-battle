using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.BattleCore.Entities;

/// <summary>
/// Domain event recorded when a missile is deactivated due to impact or leaving the sector.
/// </summary>
public sealed record MissileDeactivatedEvent : IDomainEvent
{
    public MissileDeactivatedEvent(
        Guid eventId,
        DateTimeOffset occurredAtUtc,
        MissileId missileId,
        FleetId ownerFleetId,
        MissileDeactivationReason reason,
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

        if (!Enum.IsDefined(reason))
        {
            throw new ArgumentOutOfRangeException(nameof(reason), reason, "MissileDeactivationReason must be a defined value.");
        }

        EventId = eventId;
        OccurredAtUtc = occurredAtUtc.ToUniversalTime();
        MissileId = missileId;
        OwnerFleetId = ownerFleetId;
        Reason = reason;
        Position = position;
    }

    public Guid EventId { get; }

    public DateTimeOffset OccurredAtUtc { get; }

    public MissileId MissileId { get; }

    public FleetId OwnerFleetId { get; }

    public MissileDeactivationReason Reason { get; }

    public Vector2D Position { get; }
}
