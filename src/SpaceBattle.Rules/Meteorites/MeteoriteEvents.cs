using System.Text.Json.Serialization;

using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.Rules.Meteorites;

/// <summary>
/// Domain event recorded when a meteorite spawns on the sector boundary (Flow 4.4).
/// </summary>
public sealed record MeteoriteSpawnedEvent : IDomainEvent
{
    [JsonConstructor]
    public MeteoriteSpawnedEvent(
        Guid eventId,
        DateTimeOffset occurredAtUtc,
        MeteoriteId meteoriteId,
        int tickNumber,
        Vector2D position,
        Vector2D velocity,
        double radius,
        double impactForce)
    {
        if (eventId == Guid.Empty)
        {
            throw new ArgumentException("EventId cannot be empty.", nameof(eventId));
        }

        if (occurredAtUtc == default)
        {
            throw new ArgumentException("OccurredAtUtc cannot be default.", nameof(occurredAtUtc));
        }

        if (meteoriteId.IsEmpty)
        {
            throw new ArgumentException("MeteoriteId cannot be empty.", nameof(meteoriteId));
        }

        if (tickNumber < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tickNumber), tickNumber, "TickNumber cannot be negative.");
        }

        if (velocity == Vector2D.Zero)
        {
            throw new ArgumentException("Meteorite velocity cannot be zero.", nameof(velocity));
        }

        if (!double.IsFinite(radius) || radius <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(radius), radius, "Radius must be strictly positive and finite.");
        }

        if (!double.IsFinite(impactForce) || impactForce <= 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(impactForce),
                impactForce,
                "ImpactForce must be strictly positive and finite.");
        }

        EventId = eventId;
        OccurredAtUtc = occurredAtUtc.ToUniversalTime();
        MeteoriteId = meteoriteId;
        TickNumber = tickNumber;
        Position = position;
        Velocity = velocity;
        Radius = radius;
        ImpactForce = impactForce;
    }

    public Guid EventId { get; }

    public DateTimeOffset OccurredAtUtc { get; }

    public MeteoriteId MeteoriteId { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int TickNumber { get; }

    public Vector2D Position { get; }

    public Vector2D Velocity { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public double Radius { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public double ImpactForce { get; }
}

/// <summary>
/// Domain event recorded when a meteorite advances along its constant velocity vector (Flow 4.4, V = const).
/// </summary>
public sealed record MeteoriteMovedEvent : IDomainEvent
{
    [JsonConstructor]
    public MeteoriteMovedEvent(
        Guid eventId,
        DateTimeOffset occurredAtUtc,
        MeteoriteId meteoriteId,
        Vector2D previousPosition,
        Vector2D newPosition,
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

        if (meteoriteId.IsEmpty)
        {
            throw new ArgumentException("MeteoriteId cannot be empty.", nameof(meteoriteId));
        }

        if (velocity == Vector2D.Zero)
        {
            throw new ArgumentException("Meteorite velocity cannot be zero.", nameof(velocity));
        }

        EventId = eventId;
        OccurredAtUtc = occurredAtUtc.ToUniversalTime();
        MeteoriteId = meteoriteId;
        PreviousPosition = previousPosition;
        NewPosition = newPosition;
        Velocity = velocity;
    }

    public Guid EventId { get; }

    public DateTimeOffset OccurredAtUtc { get; }

    public MeteoriteId MeteoriteId { get; }

    public Vector2D PreviousPosition { get; }

    public Vector2D NewPosition { get; }

    public Vector2D Velocity { get; }
}

/// <summary>
/// Domain event recorded when a meteorite leaves the sector or disintegrates on impact (Flows 4.4, 4.5).
/// </summary>
public sealed record MeteoriteDeactivatedEvent : IDomainEvent
{
    [JsonConstructor]
    public MeteoriteDeactivatedEvent(
        Guid eventId,
        DateTimeOffset occurredAtUtc,
        MeteoriteId meteoriteId,
        MeteoriteDeactivationReason reason,
        Vector2D lastPosition)
    {
        if (eventId == Guid.Empty)
        {
            throw new ArgumentException("EventId cannot be empty.", nameof(eventId));
        }

        if (occurredAtUtc == default)
        {
            throw new ArgumentException("OccurredAtUtc cannot be default.", nameof(occurredAtUtc));
        }

        if (meteoriteId.IsEmpty)
        {
            throw new ArgumentException("MeteoriteId cannot be empty.", nameof(meteoriteId));
        }

        if (!Enum.IsDefined(reason))
        {
            throw new ArgumentOutOfRangeException(
                nameof(reason),
                reason,
                "MeteoriteDeactivationReason must be a defined value.");
        }

        EventId = eventId;
        OccurredAtUtc = occurredAtUtc.ToUniversalTime();
        MeteoriteId = meteoriteId;
        Reason = reason;
        LastPosition = lastPosition;
    }

    public Guid EventId { get; }

    public DateTimeOffset OccurredAtUtc { get; }

    public MeteoriteId MeteoriteId { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public MeteoriteDeactivationReason Reason { get; }

    public Vector2D LastPosition { get; }
}

/// <summary>
/// Domain event recorded when continuous collision detection catches a meteorite hitting a ship (Flow 4.5).
/// </summary>
public sealed record MeteoriteShipCollisionEvent : IDomainEvent
{
    [JsonConstructor]
    public MeteoriteShipCollisionEvent(
        Guid eventId,
        DateTimeOffset occurredAtUtc,
        SessionId sessionId,
        int tickNumber,
        MeteoriteId meteoriteId,
        ShipId shipId,
        FleetId fleetId,
        double timeOfImpact,
        Vector2D contactPoint,
        double impactForce,
        bool isFatal,
        int damageQueued)
    {
        if (eventId == Guid.Empty)
        {
            throw new ArgumentException("EventId cannot be empty.", nameof(eventId));
        }

        if (occurredAtUtc == default)
        {
            throw new ArgumentException("OccurredAtUtc cannot be default.", nameof(occurredAtUtc));
        }

        if (sessionId.IsEmpty)
        {
            throw new ArgumentException("SessionId cannot be empty.", nameof(sessionId));
        }

        if (tickNumber < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tickNumber), tickNumber, "TickNumber cannot be negative.");
        }

        if (meteoriteId.IsEmpty)
        {
            throw new ArgumentException("MeteoriteId cannot be empty.", nameof(meteoriteId));
        }

        if (shipId.IsEmpty)
        {
            throw new ArgumentException("ShipId cannot be empty.", nameof(shipId));
        }

        if (fleetId.IsEmpty)
        {
            throw new ArgumentException("FleetId cannot be empty.", nameof(fleetId));
        }

        if (!double.IsFinite(timeOfImpact) || timeOfImpact < 0.0 || timeOfImpact > 1.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(timeOfImpact),
                timeOfImpact,
                "TimeOfImpact must be a finite number within [0, 1].");
        }

        if (!double.IsFinite(impactForce) || impactForce <= 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(impactForce),
                impactForce,
                "ImpactForce must be strictly positive and finite.");
        }

        if (damageQueued <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(damageQueued),
                damageQueued,
                "DamageQueued must be strictly positive.");
        }

        EventId = eventId;
        OccurredAtUtc = occurredAtUtc.ToUniversalTime();
        SessionId = sessionId;
        TickNumber = tickNumber;
        MeteoriteId = meteoriteId;
        ShipId = shipId;
        FleetId = fleetId;
        TimeOfImpact = timeOfImpact;
        ContactPoint = contactPoint;
        ImpactForce = impactForce;
        IsFatal = isFatal;
        DamageQueued = damageQueued;
    }

    public Guid EventId { get; }

    public DateTimeOffset OccurredAtUtc { get; }

    public SessionId SessionId { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int TickNumber { get; }

    public MeteoriteId MeteoriteId { get; }

    public ShipId ShipId { get; }

    public FleetId FleetId { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public double TimeOfImpact { get; }

    public Vector2D ContactPoint { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public double ImpactForce { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public bool IsFatal { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int DamageQueued { get; }
}

/// <summary>
/// Domain event recorded when continuous collision detection catches a missile hitting a meteorite (Flow 4.5).
/// </summary>
public sealed record MeteoriteMissileCollisionEvent : IDomainEvent
{
    [JsonConstructor]
    public MeteoriteMissileCollisionEvent(
        Guid eventId,
        DateTimeOffset occurredAtUtc,
        SessionId sessionId,
        int tickNumber,
        MeteoriteId meteoriteId,
        MissileId missileId,
        FleetId missileOwnerFleetId,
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

        if (sessionId.IsEmpty)
        {
            throw new ArgumentException("SessionId cannot be empty.", nameof(sessionId));
        }

        if (tickNumber < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tickNumber), tickNumber, "TickNumber cannot be negative.");
        }

        if (meteoriteId.IsEmpty)
        {
            throw new ArgumentException("MeteoriteId cannot be empty.", nameof(meteoriteId));
        }

        if (missileId.IsEmpty)
        {
            throw new ArgumentException("MissileId cannot be empty.", nameof(missileId));
        }

        if (missileOwnerFleetId.IsEmpty)
        {
            throw new ArgumentException("MissileOwnerFleetId cannot be empty.", nameof(missileOwnerFleetId));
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
        SessionId = sessionId;
        TickNumber = tickNumber;
        MeteoriteId = meteoriteId;
        MissileId = missileId;
        MissileOwnerFleetId = missileOwnerFleetId;
        TimeOfImpact = timeOfImpact;
        ContactPoint = contactPoint;
    }

    public Guid EventId { get; }

    public DateTimeOffset OccurredAtUtc { get; }

    public SessionId SessionId { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int TickNumber { get; }

    public MeteoriteId MeteoriteId { get; }

    public MissileId MissileId { get; }

    public FleetId MissileOwnerFleetId { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public double TimeOfImpact { get; }

    public Vector2D ContactPoint { get; }
}
