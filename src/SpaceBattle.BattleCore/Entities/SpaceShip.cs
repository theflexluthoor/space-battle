using System.Text.Json.Serialization;
using SpaceBattle.BattleCore.Abstractions;
using SpaceBattle.BattleCore.Catalogs;
using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Entities;

/// <summary>
/// Aggregate root representing a controllable ship in battle (Flows 3.2–3.4).
/// Stores discrete heading and scalar speed, recomputing velocity on demand with O(1) rounding error.
/// </summary>
public sealed class SpaceShip : IMovable, IRotatable
{
    private readonly List<IDomainEvent> _domainEvents = [];
    private readonly TimeProvider _timeProvider;

    private SpaceShip(
        ShipId id,
        FleetId fleetId,
        ShipClass shipClass,
        Vector2D initialPosition,
        DiscreteAngle initialHeading,
        TimeProvider timeProvider)
    {
        Id = id;
        FleetId = fleetId;
        ShipClass = shipClass;
        Position = initialPosition;
        Heading = initialHeading;
        Shield = HitPoints.Full(shipClass.MaxShield).Value;
        Hull = HitPoints.Full(shipClass.MaxHull).Value;
        Status = ShipStatus.Alive;
        _timeProvider = timeProvider;
    }

    public ShipId Id { get; }

    public FleetId FleetId { get; }

    public ShipClass ShipClass { get; }

    public Vector2D Position { get; private set; }

    public DiscreteAngle Heading { get; private set; }

    [JsonIgnore]
    public double Speed => ShipClass.Speed;

    [JsonIgnore]
    public Vector2D Velocity => Heading.ToVelocityVector(Speed).Value;

    public HitPoints Shield { get; private set; }

    public HitPoints Hull { get; private set; }

    public ShipStatus Status { get; private set; }

    [JsonIgnore]
    public bool IsAlive => Status == ShipStatus.Alive;

    [JsonIgnore]
    public IReadOnlyList<IDomainEvent> DomainEvents => Array.AsReadOnly(_domainEvents.ToArray());

    public static DomainResult<SpaceShip> Create(
        ShipId id,
        FleetId fleetId,
        ShipClass shipClass,
        Vector2D initialPosition,
        DiscreteAngle initialHeading,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);

        if (id.IsEmpty)
        {
            return DomainResult.Failure<SpaceShip>("SpaceShip.EmptyId", "Ship identifier cannot be empty.");
        }

        if (fleetId.IsEmpty)
        {
            return DomainResult.Failure<SpaceShip>("SpaceShip.EmptyFleetId", "Fleet identifier cannot be empty.");
        }

        if (shipClass is null || !shipClass.IsPublished)
        {
            return DomainResult.Failure<SpaceShip>(
                "SpaceShip.UnpublishedShipClass",
                "SpaceShip can only be instantiated from a published ship class.");
        }

        if (!initialHeading.IsInitialized)
        {
            return DomainResult.Failure<SpaceShip>(
                "SpaceShip.InvalidHeading",
                "Initial heading must be an initialized discrete angle.");
        }

        return DomainResult.Success(new SpaceShip(
            id,
            fleetId,
            shipClass,
            initialPosition,
            initialHeading,
            timeProvider));
    }

    public DomainResult MoveStraight()
    {
        if (!IsAlive)
        {
            return DomainResult.Failure("SpaceShip.Destroyed", $"Destroyed ship '{Id}' cannot move.");
        }

        Vector2D previous = Position;
        Position = Position.Add(Velocity);

        _domainEvents.Add(new ShipMovedEvent(
            Guid.NewGuid(),
            _timeProvider.GetUtcNow(),
            Id,
            FleetId,
            previous,
            Position));

        return DomainResult.Success();
    }

    public DomainResult Rotate(RotationDirection direction, int steps = 1)
    {
        if (!IsAlive)
        {
            return DomainResult.Failure("SpaceShip.Destroyed", $"Destroyed ship '{Id}' cannot rotate.");
        }

        DomainResult<DiscreteAngle> rotated = Heading.Rotate(direction, steps);
        if (rotated.IsFailure)
        {
            return DomainResult.Failure(rotated.Error);
        }

        DiscreteAngle previous = Heading;
        Heading = rotated.Value;

        _domainEvents.Add(new ShipRotatedEvent(
            Guid.NewGuid(),
            _timeProvider.GetUtcNow(),
            Id,
            FleetId,
            previous,
            Heading,
            direction,
            steps));

        return DomainResult.Success();
    }

    public DomainResult ApplyDamage(int rawDamage)
    {
        if (!IsAlive)
        {
            return DomainResult.Failure("SpaceShip.AlreadyDestroyed", $"Ship '{Id}' is already destroyed.");
        }

        if (rawDamage < 0)
        {
            return DomainResult.Failure("SpaceShip.InvalidDamage", "Damage amount cannot be negative.");
        }

        DamageAbsorptionResult shieldAbsorption = Shield.ApplyDamage(rawDamage).Value;
        ApplyResolvedDamage(shieldAbsorption.Remaining, shieldAbsorption.Absorbed, shieldAbsorption.Overflow);
        return DomainResult.Success();
    }

    public DomainResult ApplyDamage(int shieldDamage, int hullDamage)
    {
        if (!IsAlive)
        {
            return DomainResult.Failure("SpaceShip.AlreadyDestroyed", $"Ship '{Id}' is already destroyed.");
        }

        if (shieldDamage < 0 || hullDamage < 0)
        {
            return DomainResult.Failure("SpaceShip.InvalidDamage", "Shield and hull damage amounts cannot be negative.");
        }

        DamageAbsorptionResult shieldAbsorption = Shield.ApplyDamage(shieldDamage).Value;
        ApplyResolvedDamage(shieldAbsorption.Remaining, shieldAbsorption.Absorbed, hullDamage);
        return DomainResult.Success();
    }

    public DomainResult<MissileEntity> LaunchMissile(MissileId missileId, WeaponType weaponType)
    {
        if (!IsAlive)
        {
            return DomainResult.Failure<MissileEntity>(
                "SpaceShip.Destroyed",
                $"Destroyed ship '{Id}' cannot launch missiles.");
        }

        DomainResult<MissileEntity> created = MissileEntity.Create(
            missileId,
            FleetId,
            Id,
            weaponType,
            Position,
            Heading,
            _timeProvider);

        if (created.IsFailure)
        {
            return created;
        }

        MissileEntity missile = created.Value;
        _domainEvents.Add(new MissileLaunchedEvent(
            Guid.NewGuid(),
            _timeProvider.GetUtcNow(),
            missile.Id,
            FleetId,
            Id,
            weaponType.Id,
            missile.Position,
            missile.Velocity));

        return DomainResult.Success(missile);
    }

    public ShipTelemetry ToTelemetry()
    {
        return new ShipTelemetry(
            Id,
            FleetId,
            ShipClass.Id,
            Position,
            Heading,
            Speed,
            Shield,
            Hull,
            Status);
    }

    public void ClearDomainEvents()
    {
        _domainEvents.Clear();
    }

    DomainResult IMovable.Move()
    {
        return MoveStraight();
    }

    private void ApplyResolvedDamage(HitPoints remainingShield, int shieldAbsorbed, int incomingHullDamage)
    {
        DamageAbsorptionResult hullAbsorption = Hull.ApplyDamage(incomingHullDamage).Value;

        if (shieldAbsorbed == 0 && hullAbsorption.Absorbed == 0)
        {
            return;
        }

        Shield = remainingShield;
        Hull = hullAbsorption.Remaining;

        DateTimeOffset timestamp = _timeProvider.GetUtcNow();
        _domainEvents.Add(new ShipDamagedEvent(
            Guid.NewGuid(),
            timestamp,
            Id,
            FleetId,
            shieldAbsorbed,
            hullAbsorption.Absorbed,
            Shield,
            Hull));

        if (Hull.IsDepleted)
        {
            Status = ShipStatus.Destroyed;
            _domainEvents.Add(new ShipDestroyedEvent(
                Guid.NewGuid(),
                timestamp,
                Id,
                FleetId,
                Position));
        }
    }
}
