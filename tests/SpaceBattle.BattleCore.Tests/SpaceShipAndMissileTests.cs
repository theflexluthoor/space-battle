using System.Text.Json;
using SpaceBattle.BattleCore.Abstractions;
using SpaceBattle.BattleCore.Catalogs;
using SpaceBattle.BattleCore.Entities;
using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Tests;

public sealed class SpaceShipAndMissileTests
{
    private static readonly DateTimeOffset BaseTimestamp = new(2026, 12, 4, 12, 0, 0, TimeSpan.FromHours(3));
    private static readonly DateTimeOffset BaseUtcTimestamp = new(2026, 12, 4, 9, 0, 0, TimeSpan.Zero);

    private static ShipClass CreatePublishedShipClass(int maxHull = 100, int maxShield = 50, double speed = 4.0)
    {
        ShipClass shipClass = ShipClass.Create(
            ShipClassId.Create("corvette"),
            "Corvette",
            maxHull,
            maxShield,
            speed,
            hitboxRadius: 2.0,
            baseFuelCapacity: 100,
            baseAmmoCapacity: 10).Value;
        return shipClass.Publish().Value;
    }

    private static WeaponType CreatePublishedWeaponType(double missileSpeed = 10.0)
    {
        WeaponType weapon = WeaponType.Create(
            WeaponTypeId.Create("torpedo"),
            "Torpedo",
            damage: 40,
            missileSpeed,
            blastRadius: 1.5,
            cooldownTicks: 2).Value;
        return weapon.Publish().Value;
    }

    [Fact]
    public void SpaceShip_CreateValidation_ShouldRejectInvalidArguments()
    {
        FixedTimeProvider clock = new(BaseTimestamp);
        ShipId shipId = ShipId.New();
        FleetId fleetId = FleetId.New();
        ShipClass published = CreatePublishedShipClass();
        ShipClass draft = ShipClass.Create(ShipClassId.Create("draft"), "Draft", 50, 10, 3.0, 1.0, 10, 5).Value;
        DiscreteAngle heading = DiscreteAngle.Create(0).Value;

        Assert.Throws<ArgumentNullException>(() => SpaceShip.Create(shipId, fleetId, published, Vector2D.Zero, heading, null!));
        Assert.Equal("SpaceShip.EmptyId", SpaceShip.Create(default, fleetId, published, Vector2D.Zero, heading, clock).Error!.Code);
        Assert.Equal("SpaceShip.EmptyFleetId", SpaceShip.Create(shipId, default, published, Vector2D.Zero, heading, clock).Error!.Code);
        Assert.Equal("SpaceShip.UnpublishedShipClass", SpaceShip.Create(shipId, fleetId, null!, Vector2D.Zero, heading, clock).Error!.Code);
        Assert.Equal("SpaceShip.UnpublishedShipClass", SpaceShip.Create(shipId, fleetId, draft, Vector2D.Zero, heading, clock).Error!.Code);
        Assert.Equal("SpaceShip.InvalidHeading", SpaceShip.Create(shipId, fleetId, published, Vector2D.Zero, default, clock).Error!.Code);
    }

    [Fact]
    public void SpaceShip_MoveRotateLaunchAndTelemetry_ShouldUpdateStateAndEmitImmutableEventSnapshots()
    {
        FixedTimeProvider clock = new(BaseTimestamp);
        ShipId shipId = ShipId.New();
        FleetId fleetId = FleetId.New();
        ShipClass shipClass = CreatePublishedShipClass(speed: 5.0);
        WeaponType weapon = CreatePublishedWeaponType(missileSpeed: 12.0);
        DiscreteAngle east = DiscreteAngle.Create(0, 8).Value;

        SpaceShip ship = SpaceShip.Create(shipId, fleetId, shipClass, Vector2D.Zero, east, clock).Value;

        Assert.Equal(5.0, ship.Speed);
        Assert.Equal(Vector2D.Create(5.0, 0.0).Value, ship.Velocity);

        Assert.True(ship.MoveStraight().IsSuccess);
        Assert.Equal(Vector2D.Create(5.0, 0.0).Value, ship.Position);

        IMovable movable = ship;
        Assert.True(movable.Move().IsSuccess);
        Assert.Equal(Vector2D.Create(10.0, 0.0).Value, ship.Position);

        Assert.IsAssignableFrom<IRotatable>(ship);
        Assert.True(ship.Rotate(RotationDirection.CounterClockwise, 2).IsSuccess);
        Assert.Equal(2, ship.Heading.Direction);
        Assert.Equal(Vector2D.Create(0.0, 5.0).Value, ship.Velocity);

        Assert.True(ship.MoveStraight().IsSuccess);
        Assert.Equal(Vector2D.Create(10.0, 5.0).Value, ship.Position);

        // Full 360-degree CW rotation returns exact velocity with O(1) error.
        Assert.True(ship.Rotate(RotationDirection.Clockwise, 8).IsSuccess);
        Assert.Equal(2, ship.Heading.Direction);
        Assert.Equal(Vector2D.Create(0.0, 5.0).Value, ship.Velocity);

        Assert.Equal("DiscreteAngle.InvalidSteps", ship.Rotate(RotationDirection.Clockwise, 0).Error!.Code);

        MissileId missileId = MissileId.New();
        DomainResult<MissileEntity> launchResult = ship.LaunchMissile(missileId, weapon);
        Assert.True(launchResult.IsSuccess);
        MissileEntity missile = launchResult.Value;
        Assert.Equal(ship.Position, missile.Position);
        Assert.Equal(Vector2D.Create(0.0, 12.0).Value, missile.Velocity);
        Assert.Equal(fleetId, missile.OwnerFleetId);
        Assert.Equal(shipId, missile.LauncherShipId);
        Assert.Same(weapon, missile.WeaponType);

        Assert.Equal("Missile.EmptyId", ship.LaunchMissile(default, weapon).Error!.Code);

        ShipTelemetry telemetry = ship.ToTelemetry();
        Assert.Equal(shipId, telemetry.Id);
        Assert.Equal(fleetId, telemetry.FleetId);
        Assert.Equal(shipClass.Id, telemetry.ShipClassId);
        Assert.Equal(ship.Position, telemetry.Position);
        Assert.Equal(ship.Heading, telemetry.Heading);
        Assert.Equal(ship.Speed, telemetry.Speed);
        Assert.Equal(ship.Shield, telemetry.Shield);
        Assert.Equal(ship.Hull, telemetry.Hull);
        Assert.Equal(ShipStatus.Alive, telemetry.Status);

        string shipJson = JsonSerializer.Serialize(ship);
        Assert.DoesNotContain("DomainEvents", shipJson, StringComparison.Ordinal);
        Assert.DoesNotContain("\"Velocity\"", shipJson, StringComparison.Ordinal);
        Assert.DoesNotContain("\"IsAlive\"", shipJson, StringComparison.Ordinal);

        IReadOnlyList<IDomainEvent> snapshot = ship.DomainEvents;
        Assert.Equal(6, snapshot.Count);
        ShipMovedEvent move0 = Assert.IsType<ShipMovedEvent>(snapshot[0]);
        Assert.Equal(Vector2D.Zero, move0.PreviousPosition);
        Assert.Equal(Vector2D.Create(5.0, 0.0).Value, move0.CurrentPosition);
        Assert.Equal(BaseUtcTimestamp, move0.OccurredAtUtc);
        Assert.IsType<ShipMovedEvent>(snapshot[1]);
        ShipRotatedEvent rot0 = Assert.IsType<ShipRotatedEvent>(snapshot[2]);
        Assert.Equal(RotationDirection.CounterClockwise, rot0.Direction);
        Assert.Equal(2, rot0.Steps);
        Assert.IsType<ShipMovedEvent>(snapshot[3]);
        ShipRotatedEvent rot1 = Assert.IsType<ShipRotatedEvent>(snapshot[4]);
        Assert.Equal(RotationDirection.Clockwise, rot1.Direction);
        Assert.Equal(8, rot1.Steps);
        MissileLaunchedEvent launched = Assert.IsType<MissileLaunchedEvent>(snapshot[5]);
        Assert.Equal(missileId, launched.MissileId);

        ship.ClearDomainEvents();
        Assert.Empty(ship.DomainEvents);
        Assert.Equal(6, snapshot.Count);
    }

    [Fact]
    public void SpaceShip_DamageAndDestruction_ShouldSkipZeroEffectiveDamageAndBlockSubsequentActions()
    {
        FixedTimeProvider clock = new(BaseTimestamp);
        ShipClass shipClass = CreatePublishedShipClass(maxHull: 100, maxShield: 40);
        WeaponType weapon = CreatePublishedWeaponType();
        SpaceShip ship = SpaceShip.Create(
            ShipId.New(),
            FleetId.New(),
            shipClass,
            Vector2D.Create(10.0, 20.0).Value,
            DiscreteAngle.Create(0).Value,
            clock).Value;

        Assert.Equal("SpaceShip.InvalidDamage", ship.ApplyDamage(-1).Error!.Code);
        Assert.Equal("SpaceShip.InvalidDamage", ship.ApplyDamage(-1, 5).Error!.Code);
        Assert.Equal("SpaceShip.InvalidDamage", ship.ApplyDamage(5, -1).Error!.Code);

        // Zero damage must succeed without emitting a bogus ShipDamagedEvent(0, 0).
        Assert.True(ship.ApplyDamage(0).IsSuccess);
        Assert.True(ship.ApplyDamage(0, 0).IsSuccess);
        Assert.Empty(ship.DomainEvents);

        // Shield absorbs 30 of 40, hull untouched
        Assert.True(ship.ApplyDamage(30).IsSuccess);
        Assert.Equal(10, ship.Shield.Current);
        Assert.Equal(100, ship.Hull.Current);
        Assert.True(ship.IsAlive);

        // Explicit split damage: 50 to shield (only 10 absorbed, no overflow into hull!), 20 directly to hull
        Assert.True(ship.ApplyDamage(50, 20).IsSuccess);
        Assert.Equal(0, ship.Shield.Current);
        Assert.Equal(80, ship.Hull.Current);
        Assert.True(ship.IsAlive);

        // Shield-only damage on depleted shield has zero effective damage -> no event
        int countBeforeNoOp = ship.DomainEvents.Count;
        Assert.True(ship.ApplyDamage(25, 0).IsSuccess);
        Assert.Equal(countBeforeNoOp, ship.DomainEvents.Count);

        // Direct hull-only damage with depleted shield (shieldAbsorbed == 0, hullAbsorbed > 0)
        Assert.True(ship.ApplyDamage(0, 10).IsSuccess);
        Assert.Equal(70, ship.Hull.Current);

        // Raw damage 100: shield is 0, 70 absorbed by hull -> Destroyed
        Assert.True(ship.ApplyDamage(100).IsSuccess);
        Assert.Equal(0, ship.Shield.Current);
        Assert.Equal(0, ship.Hull.Current);
        Assert.Equal(ShipStatus.Destroyed, ship.Status);
        Assert.False(ship.IsAlive);

        IReadOnlyList<IDomainEvent> events = ship.DomainEvents;
        ShipDamagedEvent finalHit = Assert.IsType<ShipDamagedEvent>(events[^2]);
        ShipDestroyedEvent destroyedEvent = Assert.IsType<ShipDestroyedEvent>(events[^1]);
        Assert.Equal(0, finalHit.ShieldDamage);
        Assert.Equal(70, finalHit.HullDamage);
        Assert.Equal(finalHit.OccurredAtUtc, destroyedEvent.OccurredAtUtc);
        Assert.Equal(ship.Position, destroyedEvent.Position);

        // Destroyed ship cannot move (directly or via IMovable), rotate, launch missiles, or take further damage
        Vector2D positionAtDeath = ship.Position;
        DiscreteAngle headingAtDeath = ship.Heading;

        Assert.Equal("SpaceShip.Destroyed", ship.MoveStraight().Error!.Code);
        Assert.Equal("SpaceShip.Destroyed", ((IMovable)ship).Move().Error!.Code);
        Assert.Equal("SpaceShip.Destroyed", ship.Rotate(RotationDirection.Clockwise).Error!.Code);
        Assert.Equal("SpaceShip.Destroyed", ship.LaunchMissile(MissileId.New(), weapon).Error!.Code);
        Assert.Equal("SpaceShip.AlreadyDestroyed", ship.ApplyDamage(10).Error!.Code);
        Assert.Equal("SpaceShip.AlreadyDestroyed", ship.ApplyDamage(5, 5).Error!.Code);
        Assert.Equal(positionAtDeath, ship.Position);
        Assert.Equal(headingAtDeath, ship.Heading);
    }

    [Fact]
    public void MissileEntity_LifecycleBoundsAndLsp_ShouldWorkCorrectly()
    {
        FixedTimeProvider clock = new(BaseTimestamp);
        MissileId missileId = MissileId.New();
        FleetId fleetId = FleetId.New();
        ShipId shipId = ShipId.New();
        WeaponType published = CreatePublishedWeaponType(missileSpeed: 10.0);
        WeaponType draft = WeaponType.Create(WeaponTypeId.Create("draft-w"), "Draft", 10, 5.0, 1.0, 0).Value;
        DiscreteAngle east = DiscreteAngle.Create(0).Value;

        Assert.Throws<ArgumentNullException>(() => MissileEntity.Create(missileId, fleetId, shipId, published, Vector2D.Zero, east, null!));
        Assert.Equal("Missile.EmptyId", MissileEntity.Create(default, fleetId, shipId, published, Vector2D.Zero, east, clock).Error!.Code);
        Assert.Equal("Missile.EmptyOwnerFleetId", MissileEntity.Create(missileId, default, shipId, published, Vector2D.Zero, east, clock).Error!.Code);
        Assert.Equal("Missile.EmptyLauncherShipId", MissileEntity.Create(missileId, fleetId, default, published, Vector2D.Zero, east, clock).Error!.Code);
        Assert.Equal("Missile.UnpublishedWeaponType", MissileEntity.Create(missileId, fleetId, shipId, null!, Vector2D.Zero, east, clock).Error!.Code);
        Assert.Equal("Missile.UnpublishedWeaponType", MissileEntity.Create(missileId, fleetId, shipId, draft, Vector2D.Zero, east, clock).Error!.Code);
        Assert.Equal("Missile.InvalidHeading", MissileEntity.Create(missileId, fleetId, shipId, published, Vector2D.Zero, default, clock).Error!.Code);

        MissileEntity missile = MissileEntity.Create(missileId, fleetId, shipId, published, Vector2D.Zero, east, clock).Value;

        // LSP check (LEC06): MissileEntity implements IMovable but NOT IRotatable
        Assert.IsAssignableFrom<IMovable>(missile);
        Assert.False(typeof(IRotatable).IsAssignableFrom(typeof(MissileEntity)));

        SectorBounds bounds = SectorBounds.CreateFromSize(20.0, 20.0).Value;
        Assert.Equal("Missile.InvalidSectorBounds", missile.Advance(default).Error!.Code);

        IMovable movable = missile;
        Assert.True(movable.Move().IsSuccess); // x = 10
        Assert.True(missile.IsActive);

        Assert.True(missile.Advance(bounds).IsSuccess); // x = 20 (exact boundary -> still active)
        Assert.True(missile.IsActive);

        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(missile.Advance(bounds).IsSuccess); // x = 30 (outside -> deactivated)
        Assert.False(missile.IsActive);
        Assert.Equal(MissileDeactivationReason.OutOfBounds, missile.DeactivationReason);

        Assert.Equal("Missile.Inactive", missile.Advance().Error!.Code);
        Assert.Equal("Missile.Inactive", missile.Advance(bounds).Error!.Code);
        Assert.Equal("Missile.AlreadyInactive", missile.Deactivate(MissileDeactivationReason.HitTarget).Error!.Code);

        MissileTelemetry telemetry = missile.ToTelemetry();
        Assert.Equal(missileId, telemetry.Id);
        Assert.Equal(fleetId, telemetry.OwnerFleetId);
        Assert.Equal(shipId, telemetry.LauncherShipId);
        Assert.Equal(published.Id, telemetry.WeaponTypeId);
        Assert.Equal(Vector2D.Create(30.0, 0.0).Value, telemetry.Position);
        Assert.Equal(Vector2D.Create(10.0, 0.0).Value, telemetry.Velocity);
        Assert.False(telemetry.IsActive);

        string missileJson = JsonSerializer.Serialize(missile);
        Assert.DoesNotContain("DomainEvents", missileJson, StringComparison.Ordinal);

        IReadOnlyList<IDomainEvent> snapshot = missile.DomainEvents;
        Assert.Equal(4, snapshot.Count);
        MissileMovedEvent lastMove = Assert.IsType<MissileMovedEvent>(snapshot[^2]);
        MissileDeactivatedEvent deactivatedEvent = Assert.IsType<MissileDeactivatedEvent>(snapshot[^1]);
        Assert.Equal(lastMove.OccurredAtUtc, deactivatedEvent.OccurredAtUtc);
        Assert.Equal(BaseUtcTimestamp.AddSeconds(1), deactivatedEvent.OccurredAtUtc);

        missile.ClearDomainEvents();
        Assert.Empty(missile.DomainEvents);
        Assert.Equal(4, snapshot.Count);

        // HitTarget and invalid deactivation reason branches
        MissileEntity secondMissile = MissileEntity.Create(MissileId.New(), fleetId, shipId, published, Vector2D.Zero, east, clock).Value;
        Assert.Equal("Missile.InvalidDeactivationReason", secondMissile.Deactivate((MissileDeactivationReason)99).Error!.Code);
        Assert.True(secondMissile.Deactivate(MissileDeactivationReason.HitTarget).IsSuccess);
        Assert.Equal(MissileDeactivationReason.HitTarget, secondMissile.DeactivationReason);
    }

    [Fact]
    public void EntityDomainEvents_ShouldValidateArgumentsNormalizeUtcAndRoundTripJson()
    {
        Guid eventId = Guid.NewGuid();
        ShipId shipId = ShipId.New();
        FleetId fleetId = FleetId.New();
        PlayerId playerId = PlayerId.New();
        MissileId missileId = MissileId.New();
        WeaponTypeId weaponId = WeaponTypeId.Create("torpedo");
        DiscreteAngle angle0 = DiscreteAngle.Create(0).Value;
        DiscreteAngle angle1 = DiscreteAngle.Create(1).Value;
        HitPoints hp = HitPoints.Full(10).Value;

        ShipMovedEvent moved = new(eventId, BaseTimestamp, shipId, fleetId, Vector2D.Zero, Vector2D.UnitX);
        Assert.Equal(BaseUtcTimestamp, moved.OccurredAtUtc);
        Assert.Equal(shipId, moved.ShipId);
        Assert.Equal(fleetId, moved.FleetId);
        Assert.Equal(Vector2D.Zero, moved.PreviousPosition);
        Assert.Equal(Vector2D.UnitX, moved.CurrentPosition);
        Assert.Equal(moved, JsonSerializer.Deserialize<ShipMovedEvent>(JsonSerializer.Serialize(moved)));

        ShipRotatedEvent rotated = new(eventId, BaseTimestamp, shipId, fleetId, angle0, angle1, RotationDirection.CounterClockwise, 1);
        Assert.Equal(angle0, rotated.PreviousHeading);
        Assert.Equal(angle1, rotated.CurrentHeading);
        Assert.Equal(RotationDirection.CounterClockwise, rotated.Direction);
        Assert.Equal(1, rotated.Steps);
        Assert.Equal(shipId, rotated.ShipId);
        Assert.Equal(fleetId, rotated.FleetId);
        Assert.Equal(rotated, JsonSerializer.Deserialize<ShipRotatedEvent>(JsonSerializer.Serialize(rotated)));

        ShipDamagedEvent damaged = new(eventId, BaseTimestamp, shipId, fleetId, 5, 3, hp, hp);
        Assert.Equal(5, damaged.ShieldDamage);
        Assert.Equal(3, damaged.HullDamage);
        Assert.Equal(hp, damaged.RemainingShield);
        Assert.Equal(hp, damaged.RemainingHull);
        Assert.Equal(shipId, damaged.ShipId);
        Assert.Equal(fleetId, damaged.FleetId);
        Assert.Equal(damaged, JsonSerializer.Deserialize<ShipDamagedEvent>(JsonSerializer.Serialize(damaged)));

        ShipDestroyedEvent destroyed = new(eventId, BaseTimestamp, shipId, fleetId, Vector2D.UnitY);
        Assert.Equal(Vector2D.UnitY, destroyed.Position);
        Assert.Equal(shipId, destroyed.ShipId);
        Assert.Equal(fleetId, destroyed.FleetId);
        Assert.Equal(destroyed, JsonSerializer.Deserialize<ShipDestroyedEvent>(JsonSerializer.Serialize(destroyed)));

        MissileLaunchedEvent launched = new(eventId, BaseTimestamp, missileId, fleetId, shipId, weaponId, Vector2D.Zero, Vector2D.UnitX);
        Assert.Equal(missileId, launched.MissileId);
        Assert.Equal(fleetId, launched.OwnerFleetId);
        Assert.Equal(shipId, launched.LauncherShipId);
        Assert.Equal(weaponId, launched.WeaponTypeId);
        Assert.Equal(Vector2D.Zero, launched.Position);
        Assert.Equal(Vector2D.UnitX, launched.Velocity);
        Assert.Equal(launched, JsonSerializer.Deserialize<MissileLaunchedEvent>(JsonSerializer.Serialize(launched)));

        MissileMovedEvent missileMoved = new(eventId, BaseTimestamp, missileId, fleetId, Vector2D.Zero, Vector2D.UnitX);
        Assert.Equal(missileId, missileMoved.MissileId);
        Assert.Equal(fleetId, missileMoved.OwnerFleetId);
        Assert.Equal(Vector2D.Zero, missileMoved.PreviousPosition);
        Assert.Equal(Vector2D.UnitX, missileMoved.CurrentPosition);
        Assert.Equal(missileMoved, JsonSerializer.Deserialize<MissileMovedEvent>(JsonSerializer.Serialize(missileMoved)));

        MissileDeactivatedEvent deactivated = new(eventId, BaseTimestamp, missileId, fleetId, MissileDeactivationReason.HitTarget, Vector2D.UnitX);
        Assert.Equal(missileId, deactivated.MissileId);
        Assert.Equal(fleetId, deactivated.OwnerFleetId);
        Assert.Equal(MissileDeactivationReason.HitTarget, deactivated.Reason);
        Assert.Equal(Vector2D.UnitX, deactivated.Position);
        Assert.Equal(deactivated, JsonSerializer.Deserialize<MissileDeactivatedEvent>(JsonSerializer.Serialize(deactivated)));

        FleetDestroyedEvent fleetDestroyed = new(eventId, BaseTimestamp, fleetId, playerId);
        Assert.Equal(fleetId, fleetDestroyed.FleetId);
        Assert.Equal(playerId, fleetDestroyed.PlayerId);
        Assert.Equal(fleetDestroyed, JsonSerializer.Deserialize<FleetDestroyedEvent>(JsonSerializer.Serialize(fleetDestroyed)));

        IDomainEvent[] allEvents =
        [
            moved,
            rotated,
            damaged,
            destroyed,
            launched,
            missileMoved,
            deactivated,
            fleetDestroyed,
        ];

        foreach (IDomainEvent domainEvent in allEvents)
        {
            Assert.Equal(eventId, domainEvent.EventId);
            Assert.Equal(BaseUtcTimestamp, domainEvent.OccurredAtUtc);
        }

        Assert.Throws<ArgumentException>(() => new ShipMovedEvent(Guid.Empty, BaseTimestamp, shipId, fleetId, Vector2D.Zero, Vector2D.UnitX));
        Assert.Throws<ArgumentException>(() => new ShipMovedEvent(eventId, default, shipId, fleetId, Vector2D.Zero, Vector2D.UnitX));

        Assert.Throws<ArgumentException>(() => new ShipRotatedEvent(Guid.Empty, BaseTimestamp, shipId, fleetId, angle0, angle1, RotationDirection.Clockwise, 1));
        Assert.Throws<ArgumentException>(() => new ShipRotatedEvent(eventId, default, shipId, fleetId, angle0, angle1, RotationDirection.Clockwise, 1));

        Assert.Throws<ArgumentException>(() => new ShipDamagedEvent(Guid.Empty, BaseTimestamp, shipId, fleetId, 0, 0, hp, hp));
        Assert.Throws<ArgumentException>(() => new ShipDamagedEvent(eventId, default, shipId, fleetId, 0, 0, hp, hp));

        Assert.Throws<ArgumentException>(() => new ShipDestroyedEvent(Guid.Empty, BaseTimestamp, shipId, fleetId, Vector2D.Zero));
        Assert.Throws<ArgumentException>(() => new ShipDestroyedEvent(eventId, default, shipId, fleetId, Vector2D.Zero));

        Assert.Throws<ArgumentException>(() => new MissileLaunchedEvent(Guid.Empty, BaseTimestamp, missileId, fleetId, shipId, weaponId, Vector2D.Zero, Vector2D.UnitX));
        Assert.Throws<ArgumentException>(() => new MissileLaunchedEvent(eventId, default, missileId, fleetId, shipId, weaponId, Vector2D.Zero, Vector2D.UnitX));

        Assert.Throws<ArgumentException>(() => new MissileMovedEvent(Guid.Empty, BaseTimestamp, missileId, fleetId, Vector2D.Zero, Vector2D.UnitX));
        Assert.Throws<ArgumentException>(() => new MissileMovedEvent(eventId, default, missileId, fleetId, Vector2D.Zero, Vector2D.UnitX));

        Assert.Throws<ArgumentException>(() => new MissileDeactivatedEvent(Guid.Empty, BaseTimestamp, missileId, fleetId, MissileDeactivationReason.HitTarget, Vector2D.Zero));
        Assert.Throws<ArgumentException>(() => new MissileDeactivatedEvent(eventId, default, missileId, fleetId, MissileDeactivationReason.HitTarget, Vector2D.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MissileDeactivatedEvent(eventId, BaseTimestamp, missileId, fleetId, default, Vector2D.Zero));

        Assert.Throws<ArgumentException>(() => new FleetDestroyedEvent(Guid.Empty, BaseTimestamp, fleetId, playerId));
        Assert.Throws<ArgumentException>(() => new FleetDestroyedEvent(eventId, default, fleetId, playerId));
    }
}
