using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.BattleCore.Physics;

/// <summary>
/// Domain event recorded when a continuous collision is detected in the sector (Flow 3.5).
/// </summary>
public sealed record CollisionDetectedEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    int TickNumber,
    double TimeOfImpact,
    Vector2D ContactPoint) : IDomainEvent;

/// <summary>
/// Domain event recorded when a missile scores a direct hit on a ship (Flow 3.5).
/// </summary>
public sealed record DirectHitRecordedEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    int TickNumber,
    MissileId MissileId,
    ShipId TargetShipId,
    FleetId TargetFleetId,
    double TimeOfImpact,
    Vector2D ContactPoint,
    int RawDamage) : IDomainEvent;
