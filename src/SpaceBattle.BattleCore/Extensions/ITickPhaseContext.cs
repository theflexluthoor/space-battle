using SpaceBattle.BattleCore.Entities;
using SpaceBattle.BattleCore.Physics;
using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.BattleCore.Randomness;
using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Extensions;

/// <summary>
/// Controlled execution context passed to <see cref="ITickPhaseHook"/> plugins during deterministic tick phases.
/// Preserves aggregate encapsulation while enabling CCD reuse, batched damage queuing (HS-6),
/// missile interception, and domain event recording.
/// </summary>
public interface ITickPhaseContext
{
    SessionId SessionId { get; }

    int TickNumber { get; }

    TickPhase Phase { get; }

    SectorBounds SectorBounds { get; }

    DateTimeOffset OccurredAtUtc { get; }

    IRandomSource RandomSource { get; }

    ICollisionDetector CollisionDetector { get; }

    IReadOnlyList<FleetAggregate> Fleets { get; }

    IReadOnlyList<ShipTickTrajectory> ShipTrajectories { get; }

    IReadOnlyList<MissileTickTrajectory> MissileTrajectories { get; }

    bool TryGetScheduledMissileImpactTime(MissileId missileId, out double timeOfImpact);

    DomainResult QueueShipDamage(ShipId shipId, int rawDamage);

    DomainResult DeactivateMissile(MissileId missileId, MissileDeactivationReason reason);

    void RecordDomainEvent(IDomainEvent domainEvent);
}
