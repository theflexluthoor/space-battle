using System.Text.Json.Serialization;

using SpaceBattle.BattleCore.Abstractions;
using SpaceBattle.BattleCore.Physics;
using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.Rules.Meteorites;

/// <summary>
/// Environment hazard entity moving along a constant velocity vector (Flow 4.4, invariant V = const).
/// Implements <see cref="IMovable"/> only (never <see cref="IRotatable"/>), preserving strict LSP.
/// </summary>
public sealed class MeteoriteEntity : IMovable
{
    private readonly List<IDomainEvent> _domainEvents = [];
    private readonly TimeProvider _timeProvider;

    private MeteoriteEntity(
        MeteoriteId id,
        Vector2D initialPosition,
        Vector2D velocity,
        double radius,
        double impactForce,
        int spawnedAtTick,
        TimeProvider timeProvider)
    {
        Id = id;
        Position = initialPosition;
        Velocity = velocity;
        Radius = radius;
        ImpactForce = impactForce;
        SpawnedAtTick = spawnedAtTick;
        IsActive = true;
        _timeProvider = timeProvider;
    }

    public MeteoriteId Id { get; }

    public Vector2D Position { get; private set; }

    public Vector2D Velocity { get; }

    public double Radius { get; }

    public double ImpactForce { get; }

    public int SpawnedAtTick { get; }

    public bool IsActive { get; private set; }

    public MeteoriteDeactivationReason? DeactivationReason { get; private set; }

    [JsonIgnore]
    public IReadOnlyList<IDomainEvent> DomainEvents => Array.AsReadOnly(_domainEvents.ToArray());

    public static DomainResult<MeteoriteEntity> Create(
        MeteoriteId id,
        Vector2D initialPosition,
        Vector2D velocity,
        double radius,
        double impactForce,
        int spawnedAtTick,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);

        if (id.IsEmpty)
        {
            return DomainResult.Failure<MeteoriteEntity>(
                "Meteorite.EmptyId",
                "Meteorite identifier cannot be empty.");
        }

        if (velocity == Vector2D.Zero)
        {
            return DomainResult.Failure<MeteoriteEntity>(
                "Meteorite.ZeroVelocity",
                "Meteorite velocity must be a non-zero constant vector.");
        }

        if (!double.IsFinite(radius) || radius <= 0.0)
        {
            return DomainResult.Failure<MeteoriteEntity>(
                "Meteorite.InvalidRadius",
                "Meteorite radius must be a strictly positive finite number.");
        }

        if (!double.IsFinite(impactForce) || impactForce <= 0.0)
        {
            return DomainResult.Failure<MeteoriteEntity>(
                "Meteorite.InvalidImpactForce",
                "Meteorite impact force must be a strictly positive finite number.");
        }

        if (spawnedAtTick < 0)
        {
            return DomainResult.Failure<MeteoriteEntity>(
                "Meteorite.NegativeSpawnTick",
                "Meteorite spawn tick cannot be negative.");
        }

        return DomainResult.Success(new MeteoriteEntity(
            id,
            initialPosition,
            velocity,
            radius,
            impactForce,
            spawnedAtTick,
            timeProvider));
    }

    public DomainResult Advance()
    {
        return AdvanceCore(_timeProvider.GetUtcNow());
    }

    public DomainResult Advance(SectorBounds bounds)
    {
        if (!bounds.IsInitialized)
        {
            return DomainResult.Failure(
                "Meteorite.InvalidSectorBounds",
                "SectorBounds must be initialized.");
        }

        DateTimeOffset timestamp = _timeProvider.GetUtcNow();
        DomainResult advanceResult = AdvanceCore(timestamp);
        if (advanceResult.IsFailure)
        {
            return advanceResult;
        }

        if (!bounds.Contains(Position))
        {
            DeactivateCore(MeteoriteDeactivationReason.OutOfBounds, timestamp);
        }

        return DomainResult.Success();
    }

    public DomainResult Deactivate(MeteoriteDeactivationReason reason)
    {
        if (!IsActive)
        {
            return DomainResult.Failure(
                "Meteorite.AlreadyInactive",
                $"Meteorite '{Id}' is already inactive.");
        }

        if (!Enum.IsDefined(reason))
        {
            return DomainResult.Failure(
                "Meteorite.InvalidDeactivationReason",
                "Unsupported meteorite deactivation reason.");
        }

        DeactivateCore(reason, _timeProvider.GetUtcNow());
        return DomainResult.Success();
    }

    public SweptCircle CreateSweptCircle(Vector2D startPosition)
    {
        return SweptCircle.Create(startPosition, Position, Radius).Value;
    }

    public MeteoriteTelemetry ToTelemetry()
    {
        return new MeteoriteTelemetry(
            Id,
            Position,
            Velocity,
            Radius,
            ImpactForce,
            SpawnedAtTick,
            IsActive);
    }

    public void ClearDomainEvents()
    {
        _domainEvents.Clear();
    }

    DomainResult IMovable.Move()
    {
        return Advance();
    }

    private DomainResult AdvanceCore(DateTimeOffset timestamp)
    {
        if (!IsActive)
        {
            return DomainResult.Failure(
                "Meteorite.Inactive",
                $"Meteorite '{Id}' is inactive and cannot move.");
        }

        Vector2D previous = Position;
        Position = Position.Add(Velocity);

        _domainEvents.Add(new MeteoriteMovedEvent(
            Guid.NewGuid(),
            timestamp,
            Id,
            previous,
            Position,
            Velocity));

        return DomainResult.Success();
    }

    private void DeactivateCore(MeteoriteDeactivationReason reason, DateTimeOffset timestamp)
    {
        IsActive = false;
        DeactivationReason = reason;

        _domainEvents.Add(new MeteoriteDeactivatedEvent(
            Guid.NewGuid(),
            timestamp,
            Id,
            reason,
            Position));
    }
}
