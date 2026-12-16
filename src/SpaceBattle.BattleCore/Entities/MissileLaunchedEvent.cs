using SpaceBattle.BattleCore.Catalogs;
using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.BattleCore.Entities;

/// <summary>
/// Domain event recorded when a space ship launches a missile onto its trajectory (Flow 3.4).
/// </summary>
public sealed record MissileLaunchedEvent : IDomainEvent
{
    public MissileLaunchedEvent(
        Guid eventId,
        DateTimeOffset occurredAtUtc,
        MissileId missileId,
        FleetId ownerFleetId,
        ShipId launcherShipId,
        WeaponTypeId weaponTypeId,
        Vector2D position,
        Vector2D velocity)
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
        LauncherShipId = launcherShipId;
        WeaponTypeId = weaponTypeId;
        Position = position;
        Velocity = velocity;
    }

    public Guid EventId { get; }

    public DateTimeOffset OccurredAtUtc { get; }

    public MissileId MissileId { get; }

    public FleetId OwnerFleetId { get; }

    public ShipId LauncherShipId { get; }

    public WeaponTypeId WeaponTypeId { get; }

    public Vector2D Position { get; }

    public Vector2D Velocity { get; }
}
