using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Serialization;

using SpaceBattle.BattleCore.Abstractions;
using SpaceBattle.BattleCore.Catalogs;
using SpaceBattle.BattleCore.Entities;
using SpaceBattle.BattleCore.Policies;
using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Tests;

public sealed class SensorVisibilityTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 5, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void SensorProfile_CreateAndShouldRefreshOnTick_ShouldValidateAndFollowInterval()
    {
        SensorProfile uninitialized = default;
        Assert.False(uninitialized.IsInitialized);
        Assert.False(uninitialized.ShouldRefreshOnTick(0));

        Assert.True(SensorProfile.Create(0.0, 1).IsFailure);
        Assert.True(SensorProfile.Create(-10.0, 1).IsFailure);
        Assert.True(SensorProfile.Create(double.NaN, 1).IsFailure);
        Assert.True(SensorProfile.Create(50.0, 0).IsFailure);

        DomainResult<SensorProfile> created = SensorProfile.Create(50.0, 3);
        Assert.True(created.IsSuccess);
        SensorProfile profile = created.Value;
        Assert.True(profile.IsInitialized);
        Assert.Equal(50.0, profile.VisionRadius);
        Assert.Equal(3, profile.RefreshIntervalTicks);

        Assert.False(profile.ShouldRefreshOnTick(-1));
        Assert.True(profile.ShouldRefreshOnTick(0));
        Assert.False(profile.ShouldRefreshOnTick(1));
        Assert.False(profile.ShouldRefreshOnTick(2));
        Assert.True(profile.ShouldRefreshOnTick(3));
        Assert.False(profile.ShouldRefreshOnTick(4));
        Assert.True(profile.ShouldRefreshOnTick(6));
    }

    [Fact]
    public void PeriodicSensorPolicy_CreateAndConfigure_ShouldEmitConfiguredEventAndRejectUninitialized()
    {
        FixedTimeProvider clock = new(BaseTime);
        Assert.True(PeriodicSensorPolicy.Create(default, clock).IsFailure);

        SensorProfile profile = SensorProfile.Create(30.0, 2).Value;
        PeriodicSensorPolicy policy = PeriodicSensorPolicy.Create(profile, clock).Value;

        Assert.Equal(profile, policy.Profile);
        Assert.True(policy.ShouldRecalculate(0));
        Assert.False(policy.ShouldRecalculate(1));
        Assert.True(policy.ShouldRecalculate(2));

        SensorProfileConfiguredEvent evt = Assert.IsType<SensorProfileConfiguredEvent>(Assert.Single(policy.DomainEvents));
        Assert.NotEqual(Guid.Empty, evt.EventId);
        Assert.Equal(BaseTime, evt.OccurredAtUtc);
        Assert.Equal(profile, evt.Profile);

        policy.ClearDomainEvents();
        Assert.Empty(policy.DomainEvents);

        Assert.True(policy.Configure(default).IsFailure);
        Assert.Empty(policy.DomainEvents);

        SensorProfile updated = SensorProfile.Create(80.0, 4).Value;
        Assert.True(policy.Configure(updated).IsSuccess);
        Assert.Equal(updated, policy.Profile);
        Assert.Single(policy.DomainEvents);
    }

    [Fact]
    public void PeriodicSensorPolicy_ComputeVisibility_ShouldFilterByRadiusStatusAndSortDeterministically()
    {
        FixedTimeProvider clock = new(BaseTime);
        ShipClass shipClass = CreatePublishedShipClass();
        WeaponType weapon = CreatePublishedWeapon();

        FleetId observerFleetId = FleetId.New();
        SpaceShip observerShip = SpaceShip.Create(
            ShipId.New(),
            observerFleetId,
            shipClass,
            Vector2D.Create(0.0, 0.0).Value,
            DiscreteAngle.Create(0, 8).Value,
            clock).Value;
        FleetAggregate observerFleet = FleetAggregate.Create(observerFleetId, PlayerId.New(), [observerShip], clock).Value;

        FleetId enemyFleetId = FleetId.New();
        ShipId enemyNearIdLarge = ShipId.Parse("00000000-0000-0000-0000-000000000020");
        ShipId enemyNearIdSmall = ShipId.Parse("00000000-0000-0000-0000-000000000010");
        ShipId enemyDestroyedId = ShipId.New();
        ShipId enemyFarId = ShipId.New();

        SpaceShip enemyNearLarge = SpaceShip.Create(
            enemyNearIdLarge, enemyFleetId, shipClass, Vector2D.Create(10.0, 0.0).Value, DiscreteAngle.Create(0, 8).Value, clock).Value;
        SpaceShip enemyNearSmall = SpaceShip.Create(
            enemyNearIdSmall, enemyFleetId, shipClass, Vector2D.Create(0.0, 15.0).Value, DiscreteAngle.Create(0, 8).Value, clock).Value;
        SpaceShip enemyDestroyed = SpaceShip.Create(
            enemyDestroyedId, enemyFleetId, shipClass, Vector2D.Create(2.0, 0.0).Value, DiscreteAngle.Create(0, 8).Value, clock).Value;
        SpaceShip enemyFar = SpaceShip.Create(
            enemyFarId, enemyFleetId, shipClass, Vector2D.Create(50.0, 0.0).Value, DiscreteAngle.Create(0, 8).Value, clock).Value;

        FleetAggregate enemyFleet = FleetAggregate.Create(
            enemyFleetId,
            PlayerId.New(),
            [enemyNearLarge, enemyNearSmall, enemyDestroyed, enemyFar],
            clock).Value;
        Assert.True(enemyFleet.ApplyDamageToShip(enemyDestroyedId, rawDamage: 500).IsSuccess);

        MissileId missileIdLarge = MissileId.Parse("00000000-0000-0000-0000-000000000002");
        MissileId missileIdSmall = MissileId.Parse("00000000-0000-0000-0000-000000000001");

        MissileEntity missileNearLarge = MissileEntity.Create(
            missileIdLarge, enemyFleetId, enemyNearIdLarge, weapon, Vector2D.Create(5.0, 0.0).Value, DiscreteAngle.Create(0, 8).Value, clock).Value;
        MissileEntity missileNearSmall = MissileEntity.Create(
            missileIdSmall, enemyFleetId, enemyNearIdSmall, weapon, Vector2D.Create(0.0, 5.0).Value, DiscreteAngle.Create(0, 8).Value, clock).Value;
        MissileEntity missileFar = MissileEntity.Create(
            MissileId.New(), enemyFleetId, enemyFarId, weapon, Vector2D.Create(40.0, 0.0).Value, DiscreteAngle.Create(0, 8).Value, clock).Value;
        MissileEntity missileInactive = MissileEntity.Create(
            MissileId.New(), enemyFleetId, enemyNearIdSmall, weapon, Vector2D.Create(1.0, 0.0).Value, DiscreteAngle.Create(0, 8).Value, clock).Value;
        Assert.True(missileInactive.Deactivate(MissileDeactivationReason.HitTarget).IsSuccess);

        PeriodicSensorPolicy policy = PeriodicSensorPolicy.Create(SensorProfile.Create(20.0, 2).Value, clock).Value;

        DomainResult<FleetVisibilitySnapshot> computed = policy.ComputeVisibility(
            observerFleet,
            [observerFleet, enemyFleet],
            [missileNearLarge, missileFar, missileInactive, missileNearSmall],
            tickNumber: 4);

        Assert.True(computed.IsSuccess);
        FleetVisibilitySnapshot snapshot = computed.Value;
        Assert.Equal(observerFleetId, snapshot.ObserverFleetId);
        Assert.Equal(4, snapshot.ComputedAtTick);

        Assert.Equal(2, snapshot.VisibleEnemyShips.Count);
        Assert.Equal(enemyNearIdSmall, snapshot.VisibleEnemyShips[0].Id);
        Assert.Equal(enemyNearIdLarge, snapshot.VisibleEnemyShips[1].Id);

        Assert.Equal(2, snapshot.VisibleMissiles.Count);
        Assert.Equal(missileIdSmall, snapshot.VisibleMissiles[0].Id);
        Assert.Equal(missileIdLarge, snapshot.VisibleMissiles[1].Id);

        // Destroyed observer fleet sees nothing
        Assert.True(observerFleet.ApplyDamageToShip(observerShip.Id, rawDamage: 500).IsSuccess);
        FleetVisibilitySnapshot blindSnapshot = policy.ComputeVisibility(
            observerFleet,
            [observerFleet, enemyFleet],
            [missileNearLarge],
            tickNumber: 6).Value;

        Assert.Empty(blindSnapshot.VisibleEnemyShips);
        Assert.Empty(blindSnapshot.VisibleMissiles);
    }

    [Fact]
    public void PeriodicSensorPolicy_ComputeVisibilityWithInvalidInputs_ShouldFail()
    {
        FixedTimeProvider clock = new(BaseTime);
        ShipClass shipClass = CreatePublishedShipClass();
        FleetId fleetId = FleetId.New();
        SpaceShip ship = SpaceShip.Create(
            ShipId.New(), fleetId, shipClass, Vector2D.Zero, DiscreteAngle.Create(0, 8).Value, clock).Value;
        FleetAggregate fleet = FleetAggregate.Create(fleetId, PlayerId.New(), [ship], clock).Value;
        PeriodicSensorPolicy policy = PeriodicSensorPolicy.Create(SensorProfile.Create(20.0, 1).Value, clock).Value;

        Assert.Throws<ArgumentNullException>(() => policy.ComputeVisibility(null!, [fleet], [], 0));
        Assert.Throws<ArgumentNullException>(() => policy.ComputeVisibility(fleet, null!, [], 0));
        Assert.Throws<ArgumentNullException>(() => policy.ComputeVisibility(fleet, [fleet], null!, 0));
        Assert.True(policy.ComputeVisibility(fleet, [fleet], [], tickNumber: -1).IsFailure);
        Assert.True(policy.ComputeVisibility(fleet, [fleet, null!], [], tickNumber: 0).IsFailure);
        Assert.True(policy.ComputeVisibility(fleet, [fleet], [null!], tickNumber: 0).IsFailure);
    }

    [Fact]
    public void SensorProfileEventSnapshotAndLargeRadius_ShouldEnforceInvariantsAndAvoidOverflow()
    {
        JsonSerializerOptions options = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault };
        FixedTimeProvider clock = new(BaseTime);

        SensorProfile profile = SensorProfile.Create(25.0, 2).Value;
        Assert.Equal(profile, JsonSerializer.Deserialize<SensorProfile>(JsonSerializer.Serialize(profile, options), options));
        Assert.Throws<JsonException>(() => JsonSerializer.Serialize(default(SensorProfile), options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<SensorProfile>(
            "{\"VisionRadius\":0,\"RefreshIntervalTicks\":1}", options));

        Guid eventId = Guid.NewGuid();
        DateTimeOffset offsetTime = new(2026, 12, 5, 13, 0, 0, TimeSpan.FromHours(3));
        SensorProfileConfiguredEvent evt = new(eventId, offsetTime, profile);
        Assert.Equal(TimeSpan.Zero, evt.OccurredAtUtc.Offset);
        Assert.Equal(evt, JsonSerializer.Deserialize<SensorProfileConfiguredEvent>(JsonSerializer.Serialize(evt, options), options));

        Assert.Throws<ArgumentException>(() => new SensorProfileConfiguredEvent(Guid.Empty, offsetTime, profile));
        Assert.Throws<ArgumentException>(() => new SensorProfileConfiguredEvent(eventId, default, profile));
        Assert.Throws<ArgumentException>(() => new SensorProfileConfiguredEvent(eventId, offsetTime, default));

        // Large VisionRadius > 1.34e154 must NOT overflow VisionRadius^2 to +Infinity and reveal out-of-range enemies
        ShipClass shipClass = CreatePublishedShipClass();
        FleetId fleetAId = FleetId.New();
        FleetId fleetBId = FleetId.New();
        SpaceShip observer = SpaceShip.Create(
            ShipId.New(), fleetAId, shipClass, Vector2D.Zero, DiscreteAngle.Create(0, 8).Value, clock).Value;
        SpaceShip farEnemy = SpaceShip.Create(
            ShipId.New(), fleetBId, shipClass, Vector2D.Create(3e200, 0.0).Value, DiscreteAngle.Create(0, 8).Value, clock).Value;
        FleetAggregate fleetA = FleetAggregate.Create(fleetAId, PlayerId.New(), [observer], clock).Value;
        FleetAggregate fleetB = FleetAggregate.Create(fleetBId, PlayerId.New(), [farEnemy], clock).Value;

        PeriodicSensorPolicy hugeRadiusPolicy = PeriodicSensorPolicy.Create(SensorProfile.Create(1e200, 1).Value, clock).Value;
        Assert.IsType<ReadOnlyCollection<SpaceBattle.Contracts.Events.IDomainEvent>>(hugeRadiusPolicy.DomainEvents);

        FleetVisibilitySnapshot visibility = hugeRadiusPolicy.ComputeVisibility(fleetA, [fleetA, fleetB], [], 0).Value;
        Assert.Empty(visibility.VisibleEnemyShips);
        Assert.IsType<ReadOnlyCollection<ShipTelemetry>>(visibility.VisibleEnemyShips);
        Assert.IsType<ReadOnlyCollection<MissileTelemetry>>(visibility.VisibleMissiles);

        // Snapshot validation & JSON round-trip
        ShipTelemetry shipTelemetry = farEnemy.ToTelemetry();
        FleetVisibilitySnapshot populated = new(fleetAId, 0, [shipTelemetry], []);
        FleetVisibilitySnapshot roundTripped = JsonSerializer.Deserialize<FleetVisibilitySnapshot>(
            JsonSerializer.Serialize(populated, options), options)!;
        Assert.Equal(fleetAId, roundTripped.ObserverFleetId);
        Assert.Equal(0, roundTripped.ComputedAtTick);
        Assert.Single(roundTripped.VisibleEnemyShips);

        Assert.Throws<ArgumentException>(() => new FleetVisibilitySnapshot(default, 0, [], []));
        Assert.Throws<ArgumentOutOfRangeException>(() => new FleetVisibilitySnapshot(fleetAId, -1, [], []));
        Assert.Throws<ArgumentNullException>(() => new FleetVisibilitySnapshot(fleetAId, 0, null!, []));
        Assert.Throws<ArgumentException>(() => new FleetVisibilitySnapshot(fleetAId, 0, [null!], []));
        Assert.Throws<ArgumentNullException>(() => new FleetVisibilitySnapshot(fleetAId, 0, [], null!));
        Assert.Throws<ArgumentException>(() => new FleetVisibilitySnapshot(fleetAId, 0, [], [null!]));
    }

    private static ShipClass CreatePublishedShipClass()
    {
        ShipClass shipClass = ShipClass.Create(
            ShipClassId.Create("scout"),
            "Scout",
            maxHull: 60,
            maxShield: 20,
            speed: 6.0,
            hitboxRadius: 1.5,
            baseFuelCapacity: 20,
            baseAmmoCapacity: 5).Value;
        return shipClass.Publish().Value;
    }

    private static WeaponType CreatePublishedWeapon()
    {
        WeaponType weapon = WeaponType.Create(
            WeaponTypeId.Create("torpedo"),
            "Torpedo",
            damage: 25,
            missileSpeed: 12.0,
            blastRadius: 1.0,
            cooldownTicks: 1).Value;
        return weapon.Publish().Value;
    }
}
