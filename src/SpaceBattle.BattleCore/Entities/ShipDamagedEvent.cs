using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.BattleCore.Entities;

/// <summary>
/// Domain event recorded when damage is applied to a space ship's shields and/or hull.
/// </summary>
public sealed record ShipDamagedEvent : IDomainEvent
{
    public ShipDamagedEvent(
        Guid eventId,
        DateTimeOffset occurredAtUtc,
        ShipId shipId,
        FleetId fleetId,
        int shieldDamage,
        int hullDamage,
        HitPoints remainingShield,
        HitPoints remainingHull)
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
        ShieldDamage = shieldDamage;
        HullDamage = hullDamage;
        RemainingShield = remainingShield;
        RemainingHull = remainingHull;
    }

    public Guid EventId { get; }

    public DateTimeOffset OccurredAtUtc { get; }

    public ShipId ShipId { get; }

    public FleetId FleetId { get; }

    public int ShieldDamage { get; }

    public int HullDamage { get; }

    public HitPoints RemainingShield { get; }

    public HitPoints RemainingHull { get; }
}
