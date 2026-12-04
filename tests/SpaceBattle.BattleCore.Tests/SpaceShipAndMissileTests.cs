using SpaceBattle.BattleCore.Abstractions;
using SpaceBattle.BattleCore.Catalogs;
using SpaceBattle.BattleCore.Entities;
using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Tests;

public sealed class SpaceShipAndMissileTests
{
    private static readonly DateTimeOffset BaseTimestamp = new(2026, 12, 4, 12, 0, 0, TimeSpan.FromHours(3));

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
        _ = shipClass.Publish();
        return shipClass;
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
        _ = weapon.Publish();
        return weapon;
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
    public void SpaceShip_MoveRotateLaunchAndTelemetry_ShouldUpdateStateAndEmitEvents()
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

        Assert.Equal(5, ship.DomainEvents.Count);
        Assert.IsType<ShipMovedEvent>(ship.DomainEvents[0]);
        Assert.IsType<ShipMovedEvent>(ship.DomainEvents[1]);
        Assert.IsType<ShipRotatedEvent>(ship.DomainEvents[2]);
        Assert.IsType<ShipMovedEvent>(ship.DomainEvents[3]);
        Assert.IsType<MissileLaunchedEvent>(ship.DomainEvents[4]);

        ship.ClearDomainEvents();
        Assert.Empty(ship.DomainEvents);
    }

    [Fact]
    public void SpaceShip_DamageAndDestruction_ShouldBlockSubsequentActions()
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

        // Shield absorbs 30 of 40, hull untouched
        Assert.True(ship.ApplyDamage(30).IsSuccess);
        Assert.Equal(10, ship.Shield.Current);
        Assert.Equal(100, ship.Hull.Current);
        Assert.True(ship.IsAlive);

        // Explicit split damage (e.g. from external IDamageModel): 5 to shield, 20 directly to hull
        Assert.True(ship.ApplyDamage(5, 20).IsSuccess);
        Assert.Equal(5, ship.Shield.Current);
        Assert.Equal(80, ship.Hull.Current);
        Assert.True(ship.IsAlive);

        // Raw damage 100: shield absorbs remaining 5, 95 overflows to hull -> hull reaches 0 -> Destroyed
        Assert.True(ship.ApplyDamage(100).IsSuccess);
        Assert.Equal(0, ship.Shield.Current);
        Assert.Equal(0, ship.Hull.Current);
        Assert.Equal(ShipStatus.Destroyed, ship.Status);
        Assert.False(ship.IsAlive);

        Assert.Contains(ship.DomainEvents, static e => e is ShipDestroyedEvent);

        // Destroyed ship cannot move, rotate, launch missiles, or take further damage
        Vector2D positionAtDeath = ship.Position;
        DiscreteAngle headingAtDeath = ship.Heading;

        Assert.Equal("SpaceShip.Destroyed", ship.MoveStraight().Error!.Code);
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

        SectorBounds bounds = SectorBounds.CreateFromSize(25.0, 25.0).Value;
        Assert.Equal("Missile.InvalidSectorBounds", missile.Advance(default).Error!.Code);

        IMovable movable = missile;
        Assert.True(movable.Move().IsSuccess); // x = 10
        Assert.True(missile.IsActive);

        Assert.True(missile.Advance(bounds).IsSuccess); // x = 20 (inside)
        Assert.True(missile.IsActive);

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

        Assert.Equal(4, missile.DomainEvents.Count);
        Assert.IsType<MissileDeactivatedEvent>(missile.DomainEvents[^1]);
        missile.ClearDomainEvents();
        Assert.Empty(missile.DomainEvents);

        // HitTarget and invalid deactivation reason branches
        MissileEntity secondMissile = MissileEntity.Create(MissileId.New(), fleetId, shipId, published, Vector2D.Zero, east, clock).Value;
        Assert.Equal("Missile.InvalidDeactivationReason", secondMissile.Deactivate((MissileDeactivationReason)99).Error!.Code);
        Assert.True(secondMissile.Deactivate(MissileDeactivationReason.HitTarget).IsSuccess);
        Assert.Equal(MissileDeactivationReason.HitTarget, secondMissile.DeactivationReason);
    }

    [Fact]
    public void EntityDomainEvents_ShouldValidateEventIdAndNormalizeUtc()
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
        Assert.Equal(TimeSpan.Zero, moved.OccurredAtUtc.Offset);
        Assert.Equal(shipId, moved.ShipId);
        Assert.Equal(fleetId, moved.FleetId);
        Assert.Equal(Vector2D.Zero, moved.PreviousPosition);
        Assert.Equal(Vector2D.UnitX, moved.CurrentPosition);

        ShipRotatedEvent rotated = new(eventId, BaseTimestamp, shipId, fleetId, angle0, angle1, RotationDirection.CounterClockwise, 1);
        Assert.Equal(angle0, rotated.PreviousHeading);
        Assert.Equal(angle1, rotated.CurrentHeading);
        Assert.Equal(RotationDirection.CounterClockwise, rotated.Direction);
        Assert.Equal(1, rotated.Steps);
        Assert.Equal(shipId, rotated.ShipId);
        Assert.Equal(fleetId, rotated.FleetId);

        ShipDamagedEvent damaged = new(eventId, BaseTimestamp, shipId, fleetId, 5, 3, hp, hp);
        Assert.Equal(5, damaged.ShieldDamage);
        Assert.Equal(3, damaged.HullDamage);
        Assert.Equal(hp, damaged.RemainingShield);
        Assert.Equal(hp, damaged.RemainingHull);
        Assert.Equal(shipId, damaged.ShipId);
        Assert.Equal(fleetId, damaged.FleetId);

        ShipDestroyedEvent destroyed = new(eventId, BaseTimestamp, shipId, fleetId, Vector2D.UnitY);
        Assert.Equal(Vector2D.UnitY, destroyed.Position);
        Assert.Equal(shipId, destroyed.ShipId);
        Assert.Equal(fleetId, destroyed.FleetId);

        MissileLaunchedEvent launched = new(eventId, BaseTimestamp, missileId, fleetId, shipId, weaponId, Vector2D.Zero, Vector2D.UnitX);
        Assert.Equal(missileId, launched.MissileId);
        Assert.Equal(fleetId, launched.OwnerFleetId);
        Assert.Equal(shipId, launched.LauncherShipId);
        Assert.Equal(weaponId, launched.WeaponTypeId);
        Assert.Equal(Vector2D.Zero, launched.Position);
        Assert.Equal(Vector2D.UnitX, launched.Velocity);

        MissileMovedEvent missileMoved = new(eventId, BaseTimestamp, missileId, fleetId, Vector2D.Zero, Vector2D.UnitX);
        Assert.Equal(missileId, missileMoved.MissileId);
        Assert.Equal(fleetId, missileMoved.OwnerFleetId);
        Assert.Equal(Vector2D.Zero, missileMoved.PreviousPosition);
        Assert.Equal(Vector2D.UnitX, missileMoved.CurrentPosition);

        MissileDeactivatedEvent deactivated = new(eventId, BaseTimestamp, missileId, fleetId, MissileDeactivationReason.HitTarget, Vector2D.UnitX);
        Assert.Equal(missileId, deactivated.MissileId);
        Assert.Equal(fleetId, deactivated.OwnerFleetId);
        Assert.Equal(MissileDeactivationReason.HitTarget, deactivated.Reason);
        Assert.Equal(Vector2D.UnitX, deactivated.Position);

        FleetDestroyedEvent fleetDestroyed = new(eventId, BaseTimestamp, fleetId, playerId);
        Assert.Equal(fleetId, fleetDestroyed.FleetId);
        Assert.Equal(playerId, fleetDestroyed.PlayerId);

        Contracts.Events.IDomainEvent[] allEvents =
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

        foreach (Contracts.Events.IDomainEvent domainEvent in allEvents)
        {
            Assert.Equal(eventId, domainEvent.EventId);
            Assert.Equal(TimeSpan.Zero, domainEvent.OccurredAtUtc.Offset);
        }

        Assert.Throws<ArgumentException>(() => new ShipMovedEvent(Guid.Empty, BaseTimestamp, shipId, fleetId, Vector2D.Zero, Vector2D.UnitX));
        Assert.Throws<ArgumentException>(() => new ShipRotatedEvent(Guid.Empty, BaseTimestamp, shipId, fleetId, angle0, angle1, RotationDirection.Clockwise, 1));
        Assert.Throws<ArgumentException>(() => new ShipDamagedEvent(Guid.Empty, BaseTimestamp, shipId, fleetId, 0, 0, hp, hp));
        Assert.Throws<ArgumentException>(() => new ShipDestroyedEvent(Guid.Empty, BaseTimestamp, shipId, fleetId, Vector2D.Zero));
        Assert.Throws<ArgumentException>(() => new MissileLaunchedEvent(Guid.Empty, BaseTimestamp, missileId, fleetId, shipId, weaponId, Vector2D.Zero, Vector2D.UnitX));
        Assert.Throws<ArgumentException>(() => new MissileMovedEvent(Guid.Empty, BaseTimestamp, missileId, fleetId, Vector2D.Zero, Vector2D.UnitX));
        Assert.Throws<ArgumentException>(() => new MissileDeactivatedEvent(Guid.Empty, BaseTimestamp, missileId, fleetId, MissileDeactivationReason.HitTarget, Vector2D.Zero));
        Assert.Throws<ArgumentException>(() => new FleetDestroyedEvent(Guid.Empty, BaseTimestamp, fleetId, playerId));
    }
}
