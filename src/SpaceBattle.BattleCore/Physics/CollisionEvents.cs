using System.Text.Json.Serialization;

using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.BattleCore.Physics;

/// <summary>
/// Domain event recorded when a continuous collision is detected in the sector (Flow 3.5).
/// </summary>
public sealed record CollisionDetectedEvent : IDomainEvent
{
    [JsonConstructor]
    public CollisionDetectedEvent(
        Guid eventId,
        DateTimeOffset occurredAtUtc,
        int tickNumber,
        double timeOfImpact,
        Vector2D contactPoint)
    {
        if (eventId == Guid.Empty)
        {
            throw new ArgumentException("EventId cannot be empty.", nameof(eventId));
        }

        if (occurredAtUtc == default)
        {
            throw new ArgumentException("OccurredAtUtc cannot be default.", nameof(occurredAtUtc));
        }

        if (tickNumber < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tickNumber), tickNumber, "TickNumber cannot be negative.");
        }

        if (!double.IsFinite(timeOfImpact) || timeOfImpact < 0.0 || timeOfImpact > 1.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(timeOfImpact),
                timeOfImpact,
                "TimeOfImpact must be a finite number within [0, 1].");
        }

        EventId = eventId;
        OccurredAtUtc = occurredAtUtc.ToUniversalTime();
        TickNumber = tickNumber;
        TimeOfImpact = timeOfImpact;
        ContactPoint = contactPoint;
    }

    public Guid EventId { get; }

    public DateTimeOffset OccurredAtUtc { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int TickNumber { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public double TimeOfImpact { get; }

    public Vector2D ContactPoint { get; }
}

/// <summary>
/// Domain event recorded when a missile scores a direct hit on a ship (Flow 3.5).
/// </summary>
public sealed record DirectHitRecordedEvent : IDomainEvent
{
    [JsonConstructor]
    public DirectHitRecordedEvent(
        Guid eventId,
        DateTimeOffset occurredAtUtc,
        int tickNumber,
        MissileId missileId,
        ShipId targetShipId,
        FleetId targetFleetId,
        double timeOfImpact,
        Vector2D contactPoint,
        int rawDamage)
    {
        if (eventId == Guid.Empty)
        {
            throw new ArgumentException("EventId cannot be empty.", nameof(eventId));
        }

        if (occurredAtUtc == default)
        {
            throw new ArgumentException("OccurredAtUtc cannot be default.", nameof(occurredAtUtc));
        }

        if (tickNumber < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tickNumber), tickNumber, "TickNumber cannot be negative.");
        }

        if (missileId.IsEmpty)
        {
            throw new ArgumentException("MissileId cannot be empty.", nameof(missileId));
        }

        if (targetShipId.IsEmpty)
        {
            throw new ArgumentException("TargetShipId cannot be empty.", nameof(targetShipId));
        }

        if (targetFleetId.IsEmpty)
        {
            throw new ArgumentException("TargetFleetId cannot be empty.", nameof(targetFleetId));
        }

        if (!double.IsFinite(timeOfImpact) || timeOfImpact < 0.0 || timeOfImpact > 1.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(timeOfImpact),
                timeOfImpact,
                "TimeOfImpact must be a finite number within [0, 1].");
        }

        if (rawDamage <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(rawDamage), rawDamage, "RawDamage must be strictly positive.");
        }

        EventId = eventId;
        OccurredAtUtc = occurredAtUtc.ToUniversalTime();
        TickNumber = tickNumber;
        MissileId = missileId;
        TargetShipId = targetShipId;
        TargetFleetId = targetFleetId;
        TimeOfImpact = timeOfImpact;
        ContactPoint = contactPoint;
        RawDamage = rawDamage;
    }

    public Guid EventId { get; }

    public DateTimeOffset OccurredAtUtc { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int TickNumber { get; }

    public MissileId MissileId { get; }

    public ShipId TargetShipId { get; }

    public FleetId TargetFleetId { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public double TimeOfImpact { get; }

    public Vector2D ContactPoint { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int RawDamage { get; }
}
