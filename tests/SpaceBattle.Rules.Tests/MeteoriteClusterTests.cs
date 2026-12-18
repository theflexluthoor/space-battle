using System.Text.Json;
using System.Text.Json.Serialization;

using SpaceBattle.BattleCore.Abstractions;
using SpaceBattle.BattleCore.Catalogs;
using SpaceBattle.BattleCore.Commands;
using SpaceBattle.BattleCore.Entities;
using SpaceBattle.BattleCore.Extensions;
using SpaceBattle.BattleCore.Physics;
using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.BattleCore.Randomness;
using SpaceBattle.BattleCore.Session;
using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;
using SpaceBattle.Rules.Bus;
using SpaceBattle.Rules.Meteorites;

namespace SpaceBattle.Rules.Tests;

public sealed class MeteoriteClusterTests
{
    private static readonly DateTimeOffset BaseTimestamp = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);
    private static readonly SectorBounds Arena = SectorBounds.CreateFromSize(100.0, 100.0).Value;
    private static readonly WeaponTypeId TorpedoId = WeaponTypeId.Create("torpedo");

    [Fact]
    public void MeteoriteId_ShouldValidateParseCompareAndFormat()
    {
        MeteoriteId empty = default;
        Assert.True(empty.IsEmpty);
        Assert.Equal(Guid.Empty, empty.Value);

        MeteoriteId generated = MeteoriteId.New();
        Assert.False(generated.IsEmpty);

        Assert.Throws<ArgumentException>(() => MeteoriteId.From(Guid.Empty));
        Assert.Throws<ArgumentNullException>(() => MeteoriteId.Parse(null!));
        Assert.Throws<ArgumentException>(() => MeteoriteId.Parse("   "));

        MeteoriteId low = MeteoriteId.Parse("11111111-0000-0000-0000-000000000001");
        MeteoriteId lowCopy = MeteoriteId.From(low.Value);
        MeteoriteId high = MeteoriteId.Parse("22222222-0000-0000-0000-000000000002");
        MeteoriteId highCopy = MeteoriteId.From(high.Value);

        Assert.Equal("11111111-0000-0000-0000-000000000001", low.ToString());
        Assert.True(low.CompareTo(high) < 0);
        Assert.True(low < high);
        Assert.False(high < low);
        Assert.True(low <= high);
        Assert.True(low <= lowCopy);
        Assert.False(high <= low);
        Assert.True(high > low);
        Assert.False(low > high);
        Assert.True(high >= low);
        Assert.True(high >= highCopy);
        Assert.False(low >= high);

        // JSON round-trip as scalar value and dictionary property key + validation errors.
        string serialized = JsonSerializer.Serialize(low);
        Assert.Equal($"\"{low}\"", serialized);
        Assert.Equal(low, JsonSerializer.Deserialize<MeteoriteId>(serialized));

        Dictionary<MeteoriteId, int> keyedMap = new() { [low] = 7, [high] = 9 };
        string mapJson = JsonSerializer.Serialize(keyedMap);
        Dictionary<MeteoriteId, int>? restoredMap = JsonSerializer.Deserialize<Dictionary<MeteoriteId, int>>(mapJson);
        Assert.NotNull(restoredMap);
        Assert.Equal(7, restoredMap[low]);
        Assert.Equal(9, restoredMap[high]);

        Assert.Throws<JsonException>(() => JsonSerializer.Serialize(default(MeteoriteId)));
        Assert.Throws<JsonException>(() => JsonSerializer.Serialize(new Dictionary<MeteoriteId, int> { [default] = 1 }));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<MeteoriteId>("123"));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<MeteoriteId>("\"not-a-guid\""));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<MeteoriteId>($"\"{Guid.Empty}\""));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Dictionary<MeteoriteId, int>>("{\"invalid\": 1}"));
    }

    [Fact]
    public void MeteoriteEntity_ShouldMaintainConstantVelocityAndStrictLspWithoutRotation()
    {
        FixedTimeProvider clock = new(BaseTimestamp);
        MeteoriteId id = MeteoriteId.New();
        Vector2D start = Vector2D.Create(10.0, 20.0).Value;
        Vector2D velocity = Vector2D.Create(3.5, -1.25).Value;

        Assert.Throws<ArgumentNullException>(() => MeteoriteEntity.Create(id, start, velocity, 2.0, 50.0, 1, null!));
        Assert.Equal("Meteorite.EmptyId", MeteoriteEntity.Create(default, start, velocity, 2.0, 50.0, 1, clock).Error!.Code);
        Assert.Equal("Meteorite.ZeroVelocity", MeteoriteEntity.Create(id, start, Vector2D.Zero, 2.0, 50.0, 1, clock).Error!.Code);
        Assert.Equal("Meteorite.InvalidRadius", MeteoriteEntity.Create(id, start, velocity, 0.0, 50.0, 1, clock).Error!.Code);
        Assert.Equal("Meteorite.InvalidRadius", MeteoriteEntity.Create(id, start, velocity, double.NaN, 50.0, 1, clock).Error!.Code);
        Assert.Equal("Meteorite.InvalidImpactForce", MeteoriteEntity.Create(id, start, velocity, 2.0, 0.0, 1, clock).Error!.Code);
        Assert.Equal("Meteorite.InvalidImpactForce", MeteoriteEntity.Create(id, start, velocity, 2.0, double.PositiveInfinity, 1, clock).Error!.Code);
        Assert.Equal("Meteorite.NegativeSpawnTick", MeteoriteEntity.Create(id, start, velocity, 2.0, 50.0, -1, clock).Error!.Code);

        // Very small non-zero velocity must not underflow to zero via LengthSquared.
        MeteoriteEntity tinyVelocityRock = MeteoriteEntity.Create(
            MeteoriteId.New(),
            start,
            Vector2D.Create(1e-200, 0.0).Value,
            1.0,
            10.0,
            0,
            clock).Value;
        Assert.Equal(1e-200, tinyVelocityRock.Velocity.X);

        MeteoriteEntity meteorite = MeteoriteEntity.Create(id, start, velocity, 2.5, 65.0, 2, clock).Value;

        Assert.IsAssignableFrom<IMovable>(meteorite);
        Assert.False(typeof(IRotatable).IsAssignableFrom(typeof(MeteoriteEntity)));
        Assert.Equal(id, meteorite.Id);
        Assert.Equal(start, meteorite.Position);
        Assert.Equal(velocity, meteorite.Velocity);
        Assert.Equal(2.5, meteorite.Radius);
        Assert.Equal(65.0, meteorite.ImpactForce);
        Assert.Equal(2, meteorite.SpawnedAtTick);
        Assert.True(meteorite.IsActive);
        Assert.Null(meteorite.DeactivationReason);

        // V = const invariant over repeated moves via both Advance() and IMovable.Move().
        IMovable movable = meteorite;
        for (int step = 1; step <= 10; step++)
        {
            DomainResult moveResult = step % 2 == 0 ? movable.Move() : meteorite.Advance();
            Assert.True(moveResult.IsSuccess);
            Assert.Equal(velocity, meteorite.Velocity);
        }

        Assert.Equal(10.0 + (10 * 3.5), meteorite.Position.X, 10);
        Assert.Equal(20.0 + (10 * -1.25), meteorite.Position.Y, 10);
        Assert.Equal(10, meteorite.DomainEvents.Count);
        MeteoriteMovedEvent firstMove = Assert.IsType<MeteoriteMovedEvent>(meteorite.DomainEvents[0]);
        Assert.NotEqual(Guid.Empty, firstMove.EventId);
        Assert.Equal(BaseTimestamp, firstMove.OccurredAtUtc);
        Assert.Equal(id, firstMove.MeteoriteId);
        Assert.Equal(start, firstMove.PreviousPosition);
        Assert.Equal(start.Add(velocity), firstMove.NewPosition);
        Assert.Equal(velocity, firstMove.Velocity);

        SweptCircle sweep = meteorite.CreateSweptCircle(start);
        Assert.Equal(start, sweep.StartPosition);
        Assert.Equal(meteorite.Position, sweep.EndPosition);
        Assert.Equal(2.5, sweep.Radius);

        MeteoriteTelemetry telemetry = meteorite.ToTelemetry();
        Assert.Equal(id, telemetry.MeteoriteId);
        Assert.Equal(meteorite.Position, telemetry.Position);
        Assert.Equal(velocity, telemetry.Velocity);
        Assert.Equal(2.5, telemetry.Radius);
        Assert.Equal(65.0, telemetry.ImpactForce);
        Assert.Equal(2, telemetry.SpawnedAtTick);
        Assert.True(telemetry.IsActive);

        MeteoriteTelemetry? roundTrippedTelemetry = JsonSerializer.Deserialize<MeteoriteTelemetry>(
            JsonSerializer.Serialize(telemetry));
        Assert.Equal(telemetry, roundTrippedTelemetry);

        // Defensive read-only wrapper on DomainEvents prevents external mutation.
        IReadOnlyList<IDomainEvent> eventsSnapshot = meteorite.DomainEvents;
        Assert.IsNotType<List<IDomainEvent>>(eventsSnapshot);

        meteorite.ClearDomainEvents();
        Assert.Empty(meteorite.DomainEvents);

        // Advance(SectorBounds) validation, in-bounds movement, and out-of-bounds deactivation.
        Assert.Equal("Meteorite.InvalidSectorBounds", meteorite.Advance(default).Error!.Code);
        Assert.True(meteorite.Advance(Arena).IsSuccess);
        Assert.True(meteorite.IsActive);

        MeteoriteEntity fastRock = MeteoriteEntity.Create(
            MeteoriteId.New(),
            Vector2D.Create(98.0, 50.0).Value,
            Vector2D.Create(5.0, 0.0).Value,
            1.0,
            30.0,
            1,
            clock).Value;

        Assert.True(fastRock.Advance(Arena).IsSuccess);
        Assert.False(fastRock.IsActive);
        Assert.Equal(MeteoriteDeactivationReason.OutOfBounds, fastRock.DeactivationReason);
        Assert.Equal(2, fastRock.DomainEvents.Count);
        MeteoriteDeactivatedEvent deactivated = Assert.IsType<MeteoriteDeactivatedEvent>(fastRock.DomainEvents[1]);
        Assert.NotEqual(Guid.Empty, deactivated.EventId);
        Assert.Equal(BaseTimestamp, deactivated.OccurredAtUtc);
        Assert.Equal(fastRock.Id, deactivated.MeteoriteId);
        Assert.Equal(MeteoriteDeactivationReason.OutOfBounds, deactivated.Reason);
        Assert.Equal(fastRock.Position, deactivated.LastPosition);

        Assert.Equal("Meteorite.Inactive", fastRock.Advance().Error!.Code);
        Assert.Equal("Meteorite.Inactive", fastRock.Advance(Arena).Error!.Code);
        Assert.Equal("Meteorite.AlreadyInactive", fastRock.Deactivate(MeteoriteDeactivationReason.ImpactedShip).Error!.Code);

        Assert.Equal("Meteorite.InvalidDeactivationReason", meteorite.Deactivate((MeteoriteDeactivationReason)99).Error!.Code);
        Assert.True(meteorite.Deactivate(MeteoriteDeactivationReason.ImpactedShip).IsSuccess);
        Assert.Equal(MeteoriteDeactivationReason.ImpactedShip, meteorite.DeactivationReason);
    }

    [Fact]
    public void SpawnConfigAndBoundarySpawner_ShouldValidateRangesAndSpawnDeterministicallyOnAllEdges()
    {
        FixedTimeProvider clock = new(BaseTimestamp);

        MeteoriteSpawnConfig uninitialized = default;
        Assert.False(uninitialized.IsInitialized);
        Assert.True(MeteoriteSpawnConfig.Standard.IsInitialized);

        // MeteoriteSpawnConfig JSON round-trip and invalid payload guards.
        string configJson = JsonSerializer.Serialize(MeteoriteSpawnConfig.Standard);
        MeteoriteSpawnConfig restoredConfig = JsonSerializer.Deserialize<MeteoriteSpawnConfig>(configJson);
        Assert.Equal(MeteoriteSpawnConfig.Standard, restoredConfig);
        Assert.Throws<JsonException>(() => JsonSerializer.Serialize(uninitialized));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<MeteoriteSpawnConfig>(
            "{\"SpawnIntervalTicks\":0,\"MaxActiveMeteorites\":6,\"MinSpeed\":3,\"MaxSpeed\":8,\"MinRadius\":1.5,\"MaxRadius\":4,\"MinImpactForce\":20,\"MaxImpactForce\":120}"));

        Assert.Equal("MeteoriteSpawnConfig.InvalidSpawnInterval", MeteoriteSpawnConfig.Create(0, 5, 1.0, 2.0, 1.0, 2.0, 10.0, 20.0).Error!.Code);
        Assert.Equal("MeteoriteSpawnConfig.InvalidMaxActiveMeteorites", MeteoriteSpawnConfig.Create(1, 0, 1.0, 2.0, 1.0, 2.0, 10.0, 20.0).Error!.Code);
        Assert.Equal("MeteoriteSpawnConfig.InvalidSpeedRange", MeteoriteSpawnConfig.Create(1, 5, 0.0, 2.0, 1.0, 2.0, 10.0, 20.0).Error!.Code);
        Assert.Equal("MeteoriteSpawnConfig.InvalidSpeedRange", MeteoriteSpawnConfig.Create(1, 5, double.NaN, 2.0, 1.0, 2.0, 10.0, 20.0).Error!.Code);
        Assert.Equal("MeteoriteSpawnConfig.InvalidSpeedRange", MeteoriteSpawnConfig.Create(1, 5, 1.0, double.PositiveInfinity, 1.0, 2.0, 10.0, 20.0).Error!.Code);
        Assert.Equal("MeteoriteSpawnConfig.InvalidSpeedRange", MeteoriteSpawnConfig.Create(1, 5, 5.0, 2.0, 1.0, 2.0, 10.0, 20.0).Error!.Code);
        Assert.Equal("MeteoriteSpawnConfig.InvalidRadiusRange", MeteoriteSpawnConfig.Create(1, 5, 1.0, 2.0, 0.0, 2.0, 10.0, 20.0).Error!.Code);
        Assert.Equal("MeteoriteSpawnConfig.InvalidRadiusRange", MeteoriteSpawnConfig.Create(1, 5, 1.0, 2.0, double.NaN, 2.0, 10.0, 20.0).Error!.Code);
        Assert.Equal("MeteoriteSpawnConfig.InvalidRadiusRange", MeteoriteSpawnConfig.Create(1, 5, 1.0, 2.0, 1.0, double.PositiveInfinity, 10.0, 20.0).Error!.Code);
        Assert.Equal("MeteoriteSpawnConfig.InvalidRadiusRange", MeteoriteSpawnConfig.Create(1, 5, 1.0, 2.0, 3.0, 2.0, 10.0, 20.0).Error!.Code);
        Assert.Equal("MeteoriteSpawnConfig.InvalidImpactForceRange", MeteoriteSpawnConfig.Create(1, 5, 1.0, 2.0, 1.0, 2.0, 0.0, 20.0).Error!.Code);
        Assert.Equal("MeteoriteSpawnConfig.InvalidImpactForceRange", MeteoriteSpawnConfig.Create(1, 5, 1.0, 2.0, 1.0, 2.0, double.NaN, 20.0).Error!.Code);
        Assert.Equal("MeteoriteSpawnConfig.InvalidImpactForceRange", MeteoriteSpawnConfig.Create(1, 5, 1.0, 2.0, 1.0, 2.0, 10.0, double.PositiveInfinity).Error!.Code);
        Assert.Equal("MeteoriteSpawnConfig.InvalidImpactForceRange", MeteoriteSpawnConfig.Create(1, 5, 1.0, 2.0, 1.0, 2.0, 30.0, 20.0).Error!.Code);

        Assert.Equal("MeteoriteSpawner.UninitializedConfig", BoundaryMeteoriteSpawner.Create(uninitialized).Error!.Code);

        MeteoriteSpawnConfig config = MeteoriteSpawnConfig.Create(
            spawnIntervalTicks: 3,
            maxActiveMeteorites: 4,
            minSpeed: 2.0,
            maxSpeed: 6.0,
            minRadius: 1.5,
            maxRadius: 3.5,
            minImpactForce: 25.0,
            maxImpactForce: 95.0).Value;

        BoundaryMeteoriteSpawner spawner = BoundaryMeteoriteSpawner.Create(config).Value;
        Assert.Equal(config, spawner.Configuration);

        Assert.False(spawner.ShouldSpawn(0, 0));
        Assert.False(spawner.ShouldSpawn(1, 0));
        Assert.False(spawner.ShouldSpawn(3, 4));
        Assert.True(spawner.ShouldSpawn(3, 0));
        Assert.True(spawner.ShouldSpawn(6, 3));

        SeededRandomSource rngA = new(1337);
        SeededRandomSource rngB = new(1337);
        MeteoriteId sampleId = MeteoriteId.New();

        Assert.Throws<ArgumentNullException>(() => spawner.Spawn(sampleId, Arena, 3, null!, clock));
        Assert.Throws<ArgumentNullException>(() => spawner.Spawn(sampleId, Arena, 3, rngA, null!));
        Assert.Equal("MeteoriteSpawner.EmptyMeteoriteId", spawner.Spawn(default, Arena, 3, rngA, clock).Error!.Code);
        Assert.Equal("MeteoriteSpawner.InvalidSectorBounds", spawner.Spawn(sampleId, default, 3, rngA, clock).Error!.Code);
        Assert.Equal("MeteoriteSpawner.NegativeTick", spawner.Spawn(sampleId, Arena, -1, rngA, clock).Error!.Code);

        SectorBounds symmetricBounds = SectorBounds.Create(-50.0, 50.0, -50.0, 50.0).Value;
        bool hitLeft = false;
        bool hitRight = false;
        bool hitBottom = false;
        bool hitTop = false;

        for (int i = 0; i < 40; i++)
        {
            MeteoriteId id = MeteoriteId.New();
            MeteoriteEntity first = spawner.Spawn(id, symmetricBounds, (i + 1) * 3, rngA, clock).Value;
            MeteoriteEntity second = spawner.Spawn(id, symmetricBounds, (i + 1) * 3, rngB, clock).Value;

            Assert.Equal(first.Position, second.Position);
            Assert.Equal(first.Velocity, second.Velocity);
            Assert.Equal(first.Radius, second.Radius);
            Assert.Equal(first.ImpactForce, second.ImpactForce);
            Assert.Equal(first.SpawnedAtTick, second.SpawnedAtTick);

            Assert.True(symmetricBounds.Contains(first.Position));
            Assert.InRange(first.Velocity.Length, config.MinSpeed - 1e-9, config.MaxSpeed + 1e-9);
            Assert.InRange(first.Radius, config.MinRadius, config.MaxRadius);
            Assert.InRange(first.ImpactForce, config.MinImpactForce, config.MaxImpactForce);

            if (first.Position.X == symmetricBounds.MinX)
            {
                hitLeft = true;
                Assert.True(first.Velocity.X > 0.0);
            }
            else if (first.Position.X == symmetricBounds.MaxX)
            {
                hitRight = true;
                Assert.True(first.Velocity.X < 0.0);
            }
            else if (first.Position.Y == symmetricBounds.MinY)
            {
                hitBottom = true;
                Assert.True(first.Velocity.Y > 0.0);
            }
            else
            {
                Assert.Equal(symmetricBounds.MaxY, first.Position.Y);
                hitTop = true;
                Assert.True(first.Velocity.Y < 0.0);
            }

            Assert.True(first.Advance().IsSuccess);
            Assert.True(symmetricBounds.Contains(first.Position));
        }

        Assert.True(hitLeft && hitRight && hitBottom && hitTop);
    }

    [Fact]
    public void ThresholdMeteoriteImpactPolicy_ShouldDifferentiateFatalAndNonFatalImpacts()
    {
        FixedTimeProvider clock = new(BaseTimestamp);

        Assert.Equal("MeteoriteImpactPolicy.InvalidFatalThreshold", ThresholdMeteoriteImpactPolicy.Create(0.0, 0.5).Error!.Code);
        Assert.Equal("MeteoriteImpactPolicy.InvalidFatalThreshold", ThresholdMeteoriteImpactPolicy.Create(double.NaN, 0.5).Error!.Code);
        Assert.Equal("MeteoriteImpactPolicy.InvalidDamageMultiplier", ThresholdMeteoriteImpactPolicy.Create(80.0, 0.0).Error!.Code);
        Assert.Equal("MeteoriteImpactPolicy.InvalidDamageMultiplier", ThresholdMeteoriteImpactPolicy.Create(80.0, double.PositiveInfinity).Error!.Code);

        ThresholdMeteoriteImpactPolicy defaultPolicy = ThresholdMeteoriteImpactPolicy.CreateDefault();
        Assert.Equal(ThresholdMeteoriteImpactPolicy.DefaultFatalImpactForceThreshold, defaultPolicy.FatalImpactForceThreshold);
        Assert.Equal(ThresholdMeteoriteImpactPolicy.DefaultNonFatalDamageMultiplier, defaultPolicy.NonFatalDamageMultiplier);
        Assert.True(defaultPolicy.DestroyMeteoriteOnShipImpact);
        Assert.False(defaultPolicy.DestroyMeteoriteOnMissileImpact);

        SpaceShip ship = CreateShip(ShipId.New(), FleetId.New(), Vector2D.Create(50.0, 50.0).Value, clock, shield: 40, hull: 100);
        MeteoriteEntity lightRock = MeteoriteEntity.Create(
            MeteoriteId.New(), Vector2D.Create(10.0, 10.0).Value, Vector2D.UnitX, 1.0, 30.0, 1, clock).Value;
        MeteoriteEntity tinyRock = MeteoriteEntity.Create(
            MeteoriteId.New(), Vector2D.Create(10.0, 10.0).Value, Vector2D.UnitX, 1.0, 0.2, 1, clock).Value;
        MeteoriteEntity fatalRock = MeteoriteEntity.Create(
            MeteoriteId.New(), Vector2D.Create(10.0, 10.0).Value, Vector2D.UnitX, 3.0, 80.0, 1, clock).Value;

        Assert.Throws<ArgumentNullException>(() => defaultPolicy.EvaluateShipImpact(null!, ship));
        Assert.Throws<ArgumentNullException>(() => defaultPolicy.EvaluateShipImpact(lightRock, null!));
        Assert.Throws<ArgumentNullException>(() => defaultPolicy.EvaluateMissileImpact(null!));

        MeteoriteShipImpactOutcome lightOutcome = defaultPolicy.EvaluateShipImpact(lightRock, ship);
        Assert.False(lightOutcome.IsFatal);
        Assert.Equal(15, lightOutcome.RawDamage);
        Assert.True(lightOutcome.DestroyMeteorite);

        MeteoriteShipImpactOutcome tinyOutcome = defaultPolicy.EvaluateShipImpact(tinyRock, ship);
        Assert.False(tinyOutcome.IsFatal);
        Assert.Equal(1, tinyOutcome.RawDamage);

        MeteoriteShipImpactOutcome fatalOutcome = defaultPolicy.EvaluateShipImpact(fatalRock, ship);
        Assert.True(fatalOutcome.IsFatal);
        Assert.Equal(140, fatalOutcome.RawDamage);
        Assert.True(fatalOutcome.DestroyMeteorite);

        Assert.False(defaultPolicy.EvaluateMissileImpact(fatalRock).DestroyMeteorite);

        ThresholdMeteoriteImpactPolicy fragilePolicy = ThresholdMeteoriteImpactPolicy.Create(
            fatalImpactForceThreshold: 50.0,
            nonFatalDamageMultiplier: 1.0,
            destroyMeteoriteOnShipImpact: false,
            destroyMeteoriteOnMissileImpact: true).Value;

        Assert.False(fragilePolicy.EvaluateShipImpact(lightRock, ship).DestroyMeteorite);
        Assert.True(fragilePolicy.EvaluateMissileImpact(lightRock).DestroyMeteorite);

        // Overflow protection for huge non-fatal impact force and huge fatal ship hit points.
        ThresholdMeteoriteImpactPolicy hugeThresholdPolicy = ThresholdMeteoriteImpactPolicy.Create(
            fatalImpactForceThreshold: double.MaxValue,
            nonFatalDamageMultiplier: 10.0).Value;
        MeteoriteEntity massiveNonFatal = MeteoriteEntity.Create(
            MeteoriteId.New(), Vector2D.Zero, Vector2D.UnitX, 1.0, 1e300, 1, clock).Value;
        MeteoriteShipImpactOutcome clampedNonFatal = hugeThresholdPolicy.EvaluateShipImpact(massiveNonFatal, ship);
        Assert.False(clampedNonFatal.IsFatal);
        Assert.Equal(int.MaxValue, clampedNonFatal.RawDamage);

        SpaceShip titanShip = CreateShip(
            ShipId.New(),
            FleetId.New(),
            Vector2D.Create(50.0, 50.0).Value,
            clock,
            shield: 1_500_000_000,
            hull: 1_500_000_000);
        MeteoriteShipImpactOutcome clampedFatal = defaultPolicy.EvaluateShipImpact(fatalRock, titanShip);
        Assert.True(clampedFatal.IsFatal);
        Assert.Equal(int.MaxValue, clampedFatal.RawDamage);
    }

    [Fact]
    public void MeteoriteClusterAndCosmicHazardsRadar_ShouldEnforceInvariantsAndCanonicalOrder()
    {
        FixedTimeProvider clock = new(BaseTimestamp);
        Assert.Throws<ArgumentNullException>(() => new MeteoriteCluster(null!));
        Assert.Throws<ArgumentNullException>(() => CosmicHazardsRadar.Capture(null!, 0));

        MeteoriteCluster cluster = new(clock);
        Assert.Throws<ArgumentOutOfRangeException>(() => cluster.CaptureRadar(-1));
        Assert.Throws<ArgumentNullException>(() => cluster.AddMeteorite(null!));

        CosmicHazardsRadar emptyRadar = cluster.CaptureRadar(0);
        Assert.Equal(0, emptyRadar.TickNumber);
        Assert.Equal(0, emptyRadar.ActiveHazardCount);
        Assert.False(emptyRadar.HasActiveHazards);
        Assert.Empty(emptyRadar.ActiveMeteorites);
        Assert.False(emptyRadar.TryGetMeteorite(MeteoriteId.New(), out _));

        MeteoriteId highId = MeteoriteId.Parse("22222222-0000-0000-0000-000000000002");
        MeteoriteId lowId = MeteoriteId.Parse("11111111-0000-0000-0000-000000000001");

        MeteoriteEntity highRock = MeteoriteEntity.Create(
            highId, Vector2D.Create(99.0, 50.0).Value, Vector2D.Create(5.0, 0.0).Value, 2.0, 40.0, 1, clock).Value;
        MeteoriteEntity lowRock = MeteoriteEntity.Create(
            lowId, Vector2D.Create(20.0, 50.0).Value, Vector2D.Create(2.0, 0.0).Value, 2.0, 60.0, 1, clock).Value;
        MeteoriteEntity inactiveRock = MeteoriteEntity.Create(
            MeteoriteId.New(), Vector2D.Create(10.0, 10.0).Value, Vector2D.UnitX, 1.0, 20.0, 1, clock).Value;
        Assert.True(inactiveRock.Deactivate(MeteoriteDeactivationReason.OutOfBounds).IsSuccess);

        Assert.Equal("MeteoriteCluster.InactiveMeteorite", cluster.AddMeteorite(inactiveRock).Error!.Code);
        Assert.True(cluster.AddMeteorite(highRock).IsSuccess);
        Assert.Equal("MeteoriteCluster.DuplicateMeteoriteId", cluster.AddMeteorite(highRock).Error!.Code);
        Assert.True(cluster.AddMeteorite(lowRock).IsSuccess);

        Assert.Equal(2, cluster.ActiveCount);
        Assert.IsNotType<List<MeteoriteEntity>>(cluster.ActiveMeteorites);
        Assert.IsNotType<List<IDomainEvent>>(cluster.DomainEvents);
        Assert.Equal([lowId, highId], cluster.ActiveMeteorites.Select(static m => m.Id).ToArray());
        Assert.True(cluster.TryGetActive(lowId, out MeteoriteEntity? fetched));
        Assert.Same(lowRock, fetched);
        Assert.False(cluster.TryGetActive(MeteoriteId.New(), out _));

        // Spawn validation and failure propagation branches.
        BoundaryMeteoriteSpawner boundarySpawner = BoundaryMeteoriteSpawner.Create(MeteoriteSpawnConfig.Standard).Value;
        SeededRandomSource rng = new(42);

        Assert.Throws<ArgumentNullException>(() => cluster.TrySpawn(null!, Arena, 3, rng));
        Assert.Throws<ArgumentNullException>(() => cluster.TrySpawn(boundarySpawner, Arena, 3, null!));
        Assert.Equal("MeteoriteCluster.InvalidSectorBounds", cluster.TrySpawn(boundarySpawner, default, 3, rng).Error!.Code);
        Assert.Equal("MeteoriteCluster.NegativeTick", cluster.TrySpawn(boundarySpawner, Arena, -1, rng).Error!.Code);

        // ShouldSpawn == false on tick 1 (interval is 3) -> Success(null).
        DomainResult<MeteoriteEntity?> skippedSpawn = cluster.TrySpawn(boundarySpawner, Arena, 1, rng);
        Assert.True(skippedSpawn.IsSuccess);
        Assert.Null(skippedSpawn.Value);

        // Failing spawner propagates error.
        StubMeteoriteSpawner failingSpawner = new(
            shouldSpawn: true,
            spawnFunc: static (_, _, _, _, _) => DomainResult.Failure<MeteoriteEntity>("Stub.SpawnFailed", "Forced failure."));
        Assert.Equal("Stub.SpawnFailed", cluster.TrySpawn(failingSpawner, Arena, 3, rng).Error!.Code);

        // Spawner returning inactive meteorite fails AddMeteorite branch.
        StubMeteoriteSpawner inactiveSpawner = new(
            shouldSpawn: true,
            spawnFunc: (_, _, _, _, _) => DomainResult.Success(inactiveRock));
        Assert.Equal("MeteoriteCluster.InactiveMeteorite", cluster.TrySpawn(inactiveSpawner, Arena, 3, rng).Error!.Code);

        // Successful deterministic spawn.
        DomainResult<MeteoriteEntity?> spawned = cluster.TrySpawn(boundarySpawner, Arena, 3, rng);
        Assert.True(spawned.IsSuccess);
        Assert.NotNull(spawned.Value);
        Assert.Equal(3, cluster.ActiveCount);

        cluster.ClearDomainEvents();
        IReadOnlyList<MeteoriteTickTrajectory> trajectories = cluster.AdvanceAll();
        Assert.Equal(3, trajectories.Count);
        Assert.Equal(3, cluster.DomainEvents.Count);

        // Out-of-bounds cleanup removes highRock (now at x = 104), keeping the other 2 active.
        Assert.Equal("MeteoriteCluster.InvalidSectorBounds", cluster.DeactivateOutOfBounds(default).Error!.Code);
        DomainResult<int> oobRemoved = cluster.DeactivateOutOfBounds(Arena);
        Assert.True(oobRemoved.IsSuccess);
        Assert.Equal(1, oobRemoved.Value);
        Assert.Equal(2, cluster.ActiveCount);
        Assert.False(cluster.TryGetActive(highId, out _));

        // Direct DeactivateMeteorite error branches & success.
        Assert.Equal("MeteoriteCluster.MeteoriteNotFound", cluster.DeactivateMeteorite(highId, MeteoriteDeactivationReason.ImpactedShip).Error!.Code);
        Assert.Equal("Meteorite.InvalidDeactivationReason", cluster.DeactivateMeteorite(lowId, (MeteoriteDeactivationReason)99).Error!.Code);
        Assert.True(cluster.DeactivateMeteorite(lowId, MeteoriteDeactivationReason.ImpactedShip).IsSuccess);
        Assert.Equal(1, cluster.ActiveCount);

        CosmicHazardsRadar radar = cluster.CaptureRadar(3);
        Assert.Equal(3, radar.TickNumber);
        Assert.Equal(1, radar.ActiveHazardCount);
        Assert.True(radar.HasActiveHazards);
        Assert.True(radar.TryGetMeteorite(spawned.Value.Id, out MeteoriteTelemetry? activeEntry));
        Assert.Equal(spawned.Value.Position, activeEntry.Position);
        Assert.False(radar.TryGetMeteorite(lowId, out _));
    }

    [Fact]
    public void MeteoriteRulePluginAndHook_ShouldValidateAndCoverMultiCollisionAndDefensiveBranches()
    {
        FixedTimeProvider clock = new(BaseTimestamp);
        MeteoriteCluster cluster = new(clock);
        BoundaryMeteoriteSpawner spawner = BoundaryMeteoriteSpawner.Create(MeteoriteSpawnConfig.Standard).Value;
        ThresholdMeteoriteImpactPolicy policy = ThresholdMeteoriteImpactPolicy.CreateDefault();

        Assert.Throws<ArgumentNullException>(() => MeteoriteRulePlugin.Create(null!, spawner, policy));
        Assert.Throws<ArgumentNullException>(() => MeteoriteRulePlugin.Create(cluster, null!, policy));
        Assert.Throws<ArgumentNullException>(() => MeteoriteRulePlugin.Create(cluster, spawner, null!));
        Assert.Equal("MeteoriteRulePlugin.EmptyRuleId", MeteoriteRulePlugin.Create(cluster, spawner, policy, ruleId: default(RuleId)).Error!.Code);

        Assert.Throws<ArgumentNullException>(() => new MeteoriteTickPhaseHook(null!, spawner, policy));
        Assert.Throws<ArgumentNullException>(() => new MeteoriteTickPhaseHook(cluster, null!, policy));
        Assert.Throws<ArgumentNullException>(() => new MeteoriteTickPhaseHook(cluster, spawner, null!));

        MeteoriteRulePlugin plugin = MeteoriteRulePlugin.Create(cluster, spawner, policy).Value;
        Assert.Equal(MeteoriteRulePlugin.DefaultRuleId, plugin.Id);
        Assert.Equal(MeteoriteRulePlugin.DefaultPriority, plugin.Priority);
        Assert.Same(cluster, plugin.Cluster);
        Assert.Same(spawner, plugin.Spawner);
        Assert.Same(policy, plugin.ImpactPolicy);
        Assert.Null(plugin.ActionInterceptor);
        Assert.Same(plugin.Hook, plugin.TickPhaseHook);
        Assert.Equal(0, plugin.CaptureRadar(0).ActiveHazardCount);

        RuleId customId = RuleId.Create("rules.meteorites.custom");
        MeteoriteRulePlugin customPlugin = MeteoriteRulePlugin.Create(cluster, spawner, policy, customId, priority: 77).Value;
        Assert.Equal(customId, customPlugin.Id);
        Assert.Equal(77, customPlugin.Priority);

        Assert.Throws<ArgumentNullException>(() => plugin.Hook.OnTickPhase(null!));

        // 1) Empty trajectories + ignored TickEnd phase.
        StubTickPhaseContext emptyCollisionContext = new(TickPhase.CollisionResolution, tickNumber: 1, Arena, [], [], []);
        plugin.Hook.OnTickPhase(emptyCollisionContext);
        Assert.Empty(emptyCollisionContext.RecordedEvents);

        StubTickPhaseContext tickEndContext = new(TickPhase.TickEnd, tickNumber: 1, Arena, [], [], []);
        plugin.Hook.OnTickPhase(tickEndContext);
        Assert.Empty(tickEndContext.RecordedEvents);

        // 2) Two meteorites hitting the same missile (covers interceptedMissiles.Contains)
        //    + a third meteorite externally deactivated between EnvironmentMovement and CollisionResolution (covers !TryGetActive)
        //    + missile hit destroying meteorite when DestroyMeteoriteOnMissileImpact = true (covers !meteorite.IsActive skipping ship check).
        MeteoriteCluster fragileCluster = new(clock);
        ThresholdMeteoriteImpactPolicy destroyOnMissilePolicy = ThresholdMeteoriteImpactPolicy.Create(
            fatalImpactForceThreshold: 80.0,
            nonFatalDamageMultiplier: 0.5,
            destroyMeteoriteOnShipImpact: true,
            destroyMeteoriteOnMissileImpact: true).Value;
        MeteoriteTickPhaseHook fragileHook = new(fragileCluster, spawner, destroyOnMissilePolicy);

        MeteoriteId rock1Id = MeteoriteId.Parse("11111111-0000-0000-0000-000000000001");
        MeteoriteId rock2Id = MeteoriteId.Parse("22222222-0000-0000-0000-000000000002");
        MeteoriteId rock3Id = MeteoriteId.Parse("33333333-0000-0000-0000-000000000003");
        MeteoriteEntity rock1 = MeteoriteEntity.Create(rock1Id, Vector2D.Create(20.0, 50.0).Value, Vector2D.Create(10.0, 0.0).Value, 2.0, 90.0, 0, clock).Value;
        MeteoriteEntity rock2 = MeteoriteEntity.Create(rock2Id, Vector2D.Create(20.0, 50.0).Value, Vector2D.Create(10.0, 0.0).Value, 2.0, 90.0, 0, clock).Value;
        MeteoriteEntity rock3 = MeteoriteEntity.Create(rock3Id, Vector2D.Create(5.0, 5.0).Value, Vector2D.Create(1.0, 0.0).Value, 1.0, 20.0, 0, clock).Value;
        Assert.True(fragileCluster.AddMeteorite(rock1).IsSuccess);
        Assert.True(fragileCluster.AddMeteorite(rock2).IsSuccess);
        Assert.True(fragileCluster.AddMeteorite(rock3).IsSuccess);
        fragileCluster.ClearDomainEvents();

        fragileHook.OnTickPhase(new StubTickPhaseContext(TickPhase.EnvironmentMovement, 1, Arena, [], [], []));
        Assert.True(fragileCluster.DeactivateMeteorite(rock3Id, MeteoriteDeactivationReason.OutOfBounds).IsSuccess);
        fragileCluster.ClearDomainEvents();

        FleetId fleetId = FleetId.New();
        ShipId shipId = ShipId.New();
        FleetAggregate fleet = CreateSingleShipFleet(fleetId, PlayerId.New(), shipId, Vector2D.Create(28.0, 50.0).Value, clock);
        MissileId hitMissileId = MissileId.New();
        MissileId missMissileId = MissileId.New();

        StubTickPhaseContext missileCollisionCtx = new(
            TickPhase.CollisionResolution,
            tickNumber: 1,
            Arena,
            [fleet],
            [new ShipTickTrajectory(shipId, fleetId, SweptCircle.Create(Vector2D.Create(28.0, 50.0).Value, Vector2D.Create(28.0, 50.0).Value, 1.0).Value)],
            [
                new MissileTickTrajectory(hitMissileId, fleetId, SweptCircle.Create(Vector2D.Create(25.0, 50.0).Value, Vector2D.Create(25.0, 50.0).Value, 1.0).Value),
                new MissileTickTrajectory(missMissileId, fleetId, SweptCircle.Create(Vector2D.Create(90.0, 90.0).Value, Vector2D.Create(90.0, 90.0).Value, 1.0).Value),
            ]);

        fragileHook.OnTickPhase(missileCollisionCtx);

        // rock1 hits hitMissileId -> deactivates both missile and rock1, so rock1 never hits ship;
        // rock2 sees hitMissileId already in interceptedMissiles -> misses missMissileId -> hits ship!
        Assert.Single(missileCollisionCtx.DeactivatedMissiles);
        Assert.Equal(hitMissileId, missileCollisionCtx.DeactivatedMissiles[0]);
        Assert.Single(missileCollisionCtx.RecordedEvents.OfType<MeteoriteMissileCollisionEvent>());
        MeteoriteShipCollisionEvent shipHitByRock2 = Assert.Single(missileCollisionCtx.RecordedEvents.OfType<MeteoriteShipCollisionEvent>());
        Assert.Equal(rock2Id, shipHitByRock2.MeteoriteId);
        Assert.Equal(shipId, shipHitByRock2.ShipId);

        // 3) Multiple ship hits on the same tick:
        //    - different TimeOfImpact + identical TimeOfImpact (ShipId tie-breaker)
        //    - orphan ShipTickTrajectory (not in fleets) skipped safely
        //    - DestroyMeteoriteOnShipImpact = true (stops after earliest ship) vs false (pierces all ships).
        FleetId fleetMultiId = FleetId.New();
        ShipId shipLowId = ShipId.Parse("11111111-0000-0000-0000-000000000001");
        ShipId shipHighId = ShipId.Parse("22222222-0000-0000-0000-000000000002");
        ShipId shipLateId = ShipId.Parse("33333333-0000-0000-0000-000000000003");
        ShipId orphanShipId = ShipId.Parse("00000000-0000-0000-0000-000000000001");

        FleetAggregate multiFleet = CreateMultiShipFleet(
            fleetMultiId,
            PlayerId.New(),
            [
                (shipLowId, Vector2D.Create(25.0, 48.5).Value),
                (shipHighId, Vector2D.Create(25.0, 51.5).Value),
                (shipLateId, Vector2D.Create(35.0, 50.0).Value),
            ],
            clock);

        ShipTickTrajectory[] shipTrajectories =
        [
            new ShipTickTrajectory(shipLateId, fleetMultiId, SweptCircle.Create(Vector2D.Create(35.0, 50.0).Value, Vector2D.Create(35.0, 50.0).Value, 1.0).Value),
            new ShipTickTrajectory(shipHighId, fleetMultiId, SweptCircle.Create(Vector2D.Create(25.0, 51.5).Value, Vector2D.Create(25.0, 51.5).Value, 1.0).Value),
            new ShipTickTrajectory(shipLowId, fleetMultiId, SweptCircle.Create(Vector2D.Create(25.0, 48.5).Value, Vector2D.Create(25.0, 48.5).Value, 1.0).Value),
            new ShipTickTrajectory(orphanShipId, fleetMultiId, SweptCircle.Create(Vector2D.Create(22.0, 50.0).Value, Vector2D.Create(22.0, 50.0).Value, 1.0).Value),
        ];

        // 3a) Non-piercing meteorite hits shipLowId (earliest t, tie-broken by lowest ShipId after skipping orphan).
        MeteoriteCluster stopCluster = new(clock);
        MeteoriteEntity stopRock = MeteoriteEntity.Create(MeteoriteId.New(), Vector2D.Create(20.0, 50.0).Value, Vector2D.Create(20.0, 0.0).Value, 1.0, 30.0, 0, clock).Value;
        Assert.True(stopCluster.AddMeteorite(stopRock).IsSuccess);
        MeteoriteTickPhaseHook stopHook = new(stopCluster, spawner, policy);
        stopHook.OnTickPhase(new StubTickPhaseContext(TickPhase.EnvironmentMovement, 1, Arena, [], [], []));

        StubTickPhaseContext stopCtx = new(TickPhase.CollisionResolution, 1, Arena, [multiFleet], shipTrajectories, []);
        stopHook.OnTickPhase(stopCtx);

        MeteoriteShipCollisionEvent singleHit = Assert.Single(stopCtx.RecordedEvents.OfType<MeteoriteShipCollisionEvent>());
        Assert.Equal(shipLowId, singleHit.ShipId);

        // 3b) Piercing meteorite (DestroyMeteoriteOnShipImpact = false) hits all 3 real ships in (TimeOfImpact, ShipId) order.
        MeteoriteCluster pierceCluster = new(clock);
        MeteoriteEntity pierceRock = MeteoriteEntity.Create(MeteoriteId.New(), Vector2D.Create(20.0, 50.0).Value, Vector2D.Create(20.0, 0.0).Value, 1.0, 30.0, 0, clock).Value;
        Assert.True(pierceCluster.AddMeteorite(pierceRock).IsSuccess);
        ThresholdMeteoriteImpactPolicy piercingPolicy = ThresholdMeteoriteImpactPolicy.Create(80.0, 0.5, destroyMeteoriteOnShipImpact: false).Value;
        MeteoriteTickPhaseHook pierceHook = new(pierceCluster, spawner, piercingPolicy);
        pierceHook.OnTickPhase(new StubTickPhaseContext(TickPhase.EnvironmentMovement, 1, Arena, [], [], []));

        StubTickPhaseContext pierceCtx = new(TickPhase.CollisionResolution, 1, Arena, [multiFleet], shipTrajectories, []);
        pierceHook.OnTickPhase(pierceCtx);

        ShipId[] hitOrder = pierceCtx.RecordedEvents
            .OfType<MeteoriteShipCollisionEvent>()
            .Select(static e => e.ShipId)
            .ToArray();
        Assert.Equal([shipLowId, shipHighId, shipLateId], hitOrder);

        // 4) Unified chronological TimeOfImpact across ships and missiles:
        //    - Ship hit at t=0.2 destroys meteorite before reaching a missile behind the ship at t=0.8.
        MeteoriteCluster shipFirstCluster = new(clock);
        MeteoriteEntity shipFirstRock = MeteoriteEntity.Create(
            MeteoriteId.New(), Vector2D.Create(20.0, 50.0).Value, Vector2D.Create(20.0, 0.0).Value, 1.0, 30.0, 0, clock).Value;
        Assert.True(shipFirstCluster.AddMeteorite(shipFirstRock).IsSuccess);
        MeteoriteTickPhaseHook shipFirstHook = new(shipFirstCluster, spawner, policy);
        shipFirstHook.OnTickPhase(new StubTickPhaseContext(TickPhase.EnvironmentMovement, 1, Arena, [], [], []));

        ShipId frontShipId = ShipId.New();
        FleetId frontFleetId = FleetId.New();
        FleetAggregate frontFleet = CreateSingleShipFleet(frontFleetId, PlayerId.New(), frontShipId, Vector2D.Create(25.0, 50.0).Value, clock);
        MissileId rearMissileId = MissileId.New();

        StubTickPhaseContext shipBeforeMissileCtx = new(
            TickPhase.CollisionResolution,
            tickNumber: 1,
            Arena,
            [frontFleet],
            [new ShipTickTrajectory(frontShipId, frontFleetId, SweptCircle.Create(Vector2D.Create(25.0, 50.0).Value, Vector2D.Create(25.0, 50.0).Value, 1.0).Value)],
            [new MissileTickTrajectory(rearMissileId, frontFleetId, SweptCircle.Create(Vector2D.Create(35.0, 50.0).Value, Vector2D.Create(35.0, 50.0).Value, 1.0).Value)]);
        shipFirstHook.OnTickPhase(shipBeforeMissileCtx);

        Assert.Single(shipBeforeMissileCtx.RecordedEvents.OfType<MeteoriteShipCollisionEvent>());
        Assert.Empty(shipBeforeMissileCtx.DeactivatedMissiles);
        Assert.Empty(shipBeforeMissileCtx.RecordedEvents.OfType<MeteoriteMissileCollisionEvent>());

        // 5) Equal TimeOfImpact tie-breaker between missile (kind 0) and ship (kind 1),
        //    plus earlier-TimeOfImpact missile winning over lower-MissileId late missile.
        MeteoriteCluster tieCluster = new(clock);
        MeteoriteEntity tieRock = MeteoriteEntity.Create(
            MeteoriteId.New(), Vector2D.Create(20.0, 50.0).Value, Vector2D.Create(20.0, 0.0).Value, 1.0, 30.0, 0, clock).Value;
        Assert.True(tieCluster.AddMeteorite(tieRock).IsSuccess);
        MeteoriteTickPhaseHook tieHook = new(tieCluster, spawner, destroyOnMissilePolicy);
        tieHook.OnTickPhase(new StubTickPhaseContext(TickPhase.EnvironmentMovement, 1, Arena, [], [], []));

        MissileId earlyLowIdMissile = MissileId.Parse("22222222-0000-0000-0000-000000000002");
        MissileId earlyHighIdMissile = MissileId.Parse("99999999-0000-0000-0000-000000000009");
        MissileId lateLowIdMissile = MissileId.Parse("11111111-0000-0000-0000-000000000001");
        StubTickPhaseContext tieCtx = new(
            TickPhase.CollisionResolution,
            tickNumber: 1,
            Arena,
            [frontFleet],
            [new ShipTickTrajectory(frontShipId, frontFleetId, SweptCircle.Create(Vector2D.Create(25.0, 50.0).Value, Vector2D.Create(25.0, 50.0).Value, 1.0).Value)],
            [
                new MissileTickTrajectory(lateLowIdMissile, frontFleetId, SweptCircle.Create(Vector2D.Create(35.0, 50.0).Value, Vector2D.Create(35.0, 50.0).Value, 1.0).Value),
                new MissileTickTrajectory(earlyHighIdMissile, frontFleetId, SweptCircle.Create(Vector2D.Create(25.0, 50.0).Value, Vector2D.Create(25.0, 50.0).Value, 1.0).Value),
                new MissileTickTrajectory(earlyLowIdMissile, frontFleetId, SweptCircle.Create(Vector2D.Create(25.0, 50.0).Value, Vector2D.Create(25.0, 50.0).Value, 1.0).Value),
            ]);
        tieHook.OnTickPhase(tieCtx);

        Assert.Single(tieCtx.DeactivatedMissiles);
        Assert.Equal(earlyLowIdMissile, tieCtx.DeactivatedMissiles[0]);
        Assert.Empty(tieCtx.RecordedEvents.OfType<MeteoriteShipCollisionEvent>());

        // 6) Global cross-meteorite chronological ordering:
        //    rockHighId hits the missile EARLIER (t ~ 0.175) than rockLowId (t ~ 0.775);
        //    rockHighId must intercept the missile and disintegrate, while rockLowId survives to hit the ship behind!
        MeteoriteCluster globalOrderCluster = new(clock);
        MeteoriteId earlyHighIdRock = MeteoriteId.Parse("99999999-0000-0000-0000-000000000009");
        MeteoriteId lateLowIdRock = MeteoriteId.Parse("11111111-0000-0000-0000-000000000001");
        Assert.True(globalOrderCluster.AddMeteorite(MeteoriteEntity.Create(
            earlyHighIdRock, Vector2D.Create(24.0, 50.0).Value, Vector2D.Create(1.0, 0.0).Value, 1.5, 90.0, 0, clock).Value).IsSuccess);
        Assert.True(globalOrderCluster.AddMeteorite(MeteoriteEntity.Create(
            lateLowIdRock, Vector2D.Create(49.0, 50.0).Value, Vector2D.Create(5.0, 0.0).Value, 1.5, 90.0, 0, clock).Value).IsSuccess);
        MeteoriteTickPhaseHook globalOrderHook = new(globalOrderCluster, spawner, destroyOnMissilePolicy);
        globalOrderHook.OnTickPhase(new StubTickPhaseContext(TickPhase.EnvironmentMovement, 1, Arena, [], [], []));

        ShipId targetBehindId = ShipId.New();
        FleetAggregate targetBehindFleet = CreateSingleShipFleet(frontFleetId, PlayerId.New(), targetBehindId, Vector2D.Create(54.0, 50.0).Value, clock);
        MissileId sweepingMissileId = MissileId.New();
        StubTickPhaseContext globalOrderCtx = new(
            TickPhase.CollisionResolution,
            tickNumber: 1,
            Arena,
            [targetBehindFleet],
            [new ShipTickTrajectory(targetBehindId, frontFleetId, SweptCircle.Create(Vector2D.Create(54.0, 50.0).Value, Vector2D.Create(54.0, 50.0).Value, 1.0).Value)],
            [new MissileTickTrajectory(sweepingMissileId, frontFleetId, SweptCircle.Create(Vector2D.Create(15.0, 50.0).Value, Vector2D.Create(55.0, 50.0).Value, 1.0).Value)]);
        globalOrderHook.OnTickPhase(globalOrderCtx);

        MeteoriteMissileCollisionEvent interceptedEvt = Assert.Single(globalOrderCtx.RecordedEvents.OfType<MeteoriteMissileCollisionEvent>());
        Assert.Equal(earlyHighIdRock, interceptedEvt.MeteoriteId);
        MeteoriteShipCollisionEvent rearShipHitEvt = Assert.Single(globalOrderCtx.RecordedEvents.OfType<MeteoriteShipCollisionEvent>());
        Assert.Equal(lateLowIdRock, rearShipHitEvt.MeteoriteId);
        Assert.Equal(targetBehindId, rearShipHitEvt.ShipId);

        // 7) Failed context.DeactivateMissile and context.QueueShipDamage must NOT emit phantom collision events or destroy meteorites.
        MeteoriteCluster guardCluster = new(clock);
        MeteoriteId guardRockId = MeteoriteId.New();
        Assert.True(guardCluster.AddMeteorite(MeteoriteEntity.Create(
            guardRockId, Vector2D.Create(20.0, 50.0).Value, Vector2D.Create(10.0, 0.0).Value, 1.5, 90.0, 0, clock).Value).IsSuccess);
        MeteoriteTickPhaseHook guardHook = new(guardCluster, spawner, destroyOnMissilePolicy);
        guardHook.OnTickPhase(new StubTickPhaseContext(TickPhase.EnvironmentMovement, 1, Arena, [], [], []));

        StubTickPhaseContext failingCtx = new(
            TickPhase.CollisionResolution,
            tickNumber: 1,
            Arena,
            [frontFleet],
            [new ShipTickTrajectory(frontShipId, frontFleetId, SweptCircle.Create(Vector2D.Create(25.0, 50.0).Value, Vector2D.Create(25.0, 50.0).Value, 1.0).Value)],
            [new MissileTickTrajectory(MissileId.New(), frontFleetId, SweptCircle.Create(Vector2D.Create(23.0, 50.0).Value, Vector2D.Create(23.0, 50.0).Value, 1.0).Value)],
            failDeactivateMissile: true,
            failQueueShipDamage: true);
        guardHook.OnTickPhase(failingCtx);

        Assert.Empty(failingCtx.RecordedEvents.OfType<MeteoriteMissileCollisionEvent>());
        Assert.Empty(failingCtx.RecordedEvents.OfType<MeteoriteShipCollisionEvent>());
        Assert.True(guardCluster.TryGetActive(guardRockId, out _));
    }

    [Fact]
    public void TelemetryRadarAndEvents_ShouldValidateInvariantsNormalizeUtcAndRoundTripJson()
    {
        JsonSerializerOptions strictOptions = new()
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
        };

        MeteoriteId idLow = MeteoriteId.Parse("11111111-0000-0000-0000-000000000001");
        MeteoriteId idHigh = MeteoriteId.Parse("22222222-0000-0000-0000-000000000002");
        SessionId sessionId = SessionId.New();
        ShipId shipId = ShipId.New();
        FleetId fleetId = FleetId.New();
        MissileId missileId = MissileId.New();
        Vector2D pos = Vector2D.Create(12.0, 34.0).Value;
        Vector2D nextPos = Vector2D.Create(15.0, 34.0).Value;
        Vector2D vel = Vector2D.Create(3.0, 0.0).Value;
        DateTimeOffset nonUtc = new(2026, 12, 17, 15, 0, 0, TimeSpan.FromHours(3));
        DateTimeOffset expectedUtc = nonUtc.ToUniversalTime();

        // 1) MeteoriteTelemetry validation + JSON round-trip.
        Assert.Throws<ArgumentException>(() => new MeteoriteTelemetry(default, pos, vel, 1.0, 10.0, 0, true));
        Assert.Throws<ArgumentException>(() => new MeteoriteTelemetry(idLow, pos, Vector2D.Zero, 1.0, 10.0, 0, true));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MeteoriteTelemetry(idLow, pos, vel, 0.0, 10.0, 0, true));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MeteoriteTelemetry(idLow, pos, vel, double.NaN, 10.0, 0, true));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MeteoriteTelemetry(idLow, pos, vel, 1.0, 0.0, 0, true));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MeteoriteTelemetry(idLow, pos, vel, 1.0, double.PositiveInfinity, 0, true));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MeteoriteTelemetry(idLow, pos, vel, 1.0, 10.0, -1, true));

        MeteoriteTelemetry telLow = new(idLow, pos, vel, 2.0, 40.0, 0, isActive: false);
        MeteoriteTelemetry telHigh = new(idHigh, nextPos, vel, 3.0, 90.0, 3, isActive: true);
        Assert.Equal(telLow, JsonSerializer.Deserialize<MeteoriteTelemetry>(JsonSerializer.Serialize(telLow, strictOptions), strictOptions));

        // 2) CosmicHazardsRadar JSON round-trip (including canonical re-ordering and invalid payloads).
        FixedTimeProvider clock = new(expectedUtc);
        MeteoriteCluster cluster = new(clock);
        Assert.True(cluster.AddMeteorite(MeteoriteEntity.Create(idHigh, nextPos, vel, 3.0, 90.0, 3, clock).Value).IsSuccess);
        Assert.True(cluster.AddMeteorite(MeteoriteEntity.Create(idLow, pos, vel, 2.0, 40.0, 0, clock).Value).IsSuccess);

        CosmicHazardsRadar radar = cluster.CaptureRadar(5);
        string radarJson = JsonSerializer.Serialize(radar, strictOptions);
        CosmicHazardsRadar? restoredRadar = JsonSerializer.Deserialize<CosmicHazardsRadar>(radarJson, strictOptions);
        Assert.NotNull(restoredRadar);
        Assert.Equal(5, restoredRadar.TickNumber);
        Assert.Equal(2, restoredRadar.ActiveHazardCount);
        Assert.True(restoredRadar.HasActiveHazards);
        Assert.Equal(radar.ActiveMeteorites, restoredRadar.ActiveMeteorites);
        Assert.True(restoredRadar.TryGetMeteorite(idLow, out _));

        string unsortedRadarJson = $"{{\"TickNumber\":4,\"ActiveMeteorites\":[{JsonSerializer.Serialize(telHigh)},{JsonSerializer.Serialize(telLow)}]}}";
        CosmicHazardsRadar? sortedRadar = JsonSerializer.Deserialize<CosmicHazardsRadar>(unsortedRadarJson);
        Assert.NotNull(sortedRadar);
        Assert.Equal([idLow, idHigh], sortedRadar.ActiveMeteorites.Select(static m => m.MeteoriteId).ToArray());

        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<CosmicHazardsRadar>("{\"TickNumber\":-1,\"ActiveMeteorites\":[]}"));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<CosmicHazardsRadar>("{\"TickNumber\":1,\"ActiveMeteorites\":null}"));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<CosmicHazardsRadar>("{\"TickNumber\":1,\"ActiveMeteorites\":[null]}"));
        string duplicateRadarJson = $"{{\"TickNumber\":1,\"ActiveMeteorites\":[{JsonSerializer.Serialize(telLow)},{JsonSerializer.Serialize(telLow)}]}}";
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<CosmicHazardsRadar>(duplicateRadarJson));

        // 3) MeteoriteSpawnedEvent validation + UTC normalization + JSON round-trip.
        Guid eventId = Guid.NewGuid();
        Assert.Throws<ArgumentException>(() => new MeteoriteSpawnedEvent(Guid.Empty, nonUtc, idLow, 1, pos, vel, 1.0, 10.0));
        Assert.Throws<ArgumentException>(() => new MeteoriteSpawnedEvent(eventId, default, idLow, 1, pos, vel, 1.0, 10.0));
        Assert.Throws<ArgumentException>(() => new MeteoriteSpawnedEvent(eventId, nonUtc, default, 1, pos, vel, 1.0, 10.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MeteoriteSpawnedEvent(eventId, nonUtc, idLow, -1, pos, vel, 1.0, 10.0));
        Assert.Throws<ArgumentException>(() => new MeteoriteSpawnedEvent(eventId, nonUtc, idLow, 1, pos, Vector2D.Zero, 1.0, 10.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MeteoriteSpawnedEvent(eventId, nonUtc, idLow, 1, pos, vel, 0.0, 10.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MeteoriteSpawnedEvent(eventId, nonUtc, idLow, 1, pos, vel, double.NaN, 10.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MeteoriteSpawnedEvent(eventId, nonUtc, idLow, 1, pos, vel, 1.0, 0.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MeteoriteSpawnedEvent(eventId, nonUtc, idLow, 1, pos, vel, 1.0, double.PositiveInfinity));

        MeteoriteSpawnedEvent spawnedEvent = new(eventId, nonUtc, idLow, 0, pos, vel, 2.0, 50.0);
        Assert.Equal(expectedUtc, spawnedEvent.OccurredAtUtc);
        Assert.Equal(spawnedEvent, JsonSerializer.Deserialize<MeteoriteSpawnedEvent>(JsonSerializer.Serialize(spawnedEvent, strictOptions), strictOptions));

        // 4) MeteoriteMovedEvent validation + UTC normalization + JSON round-trip.
        Assert.Throws<ArgumentException>(() => new MeteoriteMovedEvent(Guid.Empty, nonUtc, idLow, pos, nextPos, vel));
        Assert.Throws<ArgumentException>(() => new MeteoriteMovedEvent(eventId, default, idLow, pos, nextPos, vel));
        Assert.Throws<ArgumentException>(() => new MeteoriteMovedEvent(eventId, nonUtc, default, pos, nextPos, vel));
        Assert.Throws<ArgumentException>(() => new MeteoriteMovedEvent(eventId, nonUtc, idLow, pos, nextPos, Vector2D.Zero));

        MeteoriteMovedEvent movedEvent = new(eventId, nonUtc, idLow, pos, nextPos, vel);
        Assert.Equal(expectedUtc, movedEvent.OccurredAtUtc);
        Assert.Equal(movedEvent, JsonSerializer.Deserialize<MeteoriteMovedEvent>(JsonSerializer.Serialize(movedEvent, strictOptions), strictOptions));

        // 5) MeteoriteDeactivatedEvent validation + UTC normalization + JSON round-trip.
        Assert.Throws<ArgumentException>(() => new MeteoriteDeactivatedEvent(Guid.Empty, nonUtc, idLow, MeteoriteDeactivationReason.OutOfBounds, pos));
        Assert.Throws<ArgumentException>(() => new MeteoriteDeactivatedEvent(eventId, default, idLow, MeteoriteDeactivationReason.OutOfBounds, pos));
        Assert.Throws<ArgumentException>(() => new MeteoriteDeactivatedEvent(eventId, nonUtc, default, MeteoriteDeactivationReason.OutOfBounds, pos));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MeteoriteDeactivatedEvent(eventId, nonUtc, idLow, (MeteoriteDeactivationReason)99, pos));

        MeteoriteDeactivatedEvent deactivatedEvent = new(eventId, nonUtc, idLow, MeteoriteDeactivationReason.ImpactedShip, pos);
        Assert.Equal(expectedUtc, deactivatedEvent.OccurredAtUtc);
        Assert.Equal(deactivatedEvent, JsonSerializer.Deserialize<MeteoriteDeactivatedEvent>(JsonSerializer.Serialize(deactivatedEvent, strictOptions), strictOptions));

        // 6) MeteoriteShipCollisionEvent validation + UTC normalization + JSON round-trip.
        Assert.Throws<ArgumentException>(() => new MeteoriteShipCollisionEvent(Guid.Empty, nonUtc, sessionId, 1, idLow, shipId, fleetId, 0.5, pos, 50.0, false, 25));
        Assert.Throws<ArgumentException>(() => new MeteoriteShipCollisionEvent(eventId, default, sessionId, 1, idLow, shipId, fleetId, 0.5, pos, 50.0, false, 25));
        Assert.Throws<ArgumentException>(() => new MeteoriteShipCollisionEvent(eventId, nonUtc, default, 1, idLow, shipId, fleetId, 0.5, pos, 50.0, false, 25));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MeteoriteShipCollisionEvent(eventId, nonUtc, sessionId, -1, idLow, shipId, fleetId, 0.5, pos, 50.0, false, 25));
        Assert.Throws<ArgumentException>(() => new MeteoriteShipCollisionEvent(eventId, nonUtc, sessionId, 1, default, shipId, fleetId, 0.5, pos, 50.0, false, 25));
        Assert.Throws<ArgumentException>(() => new MeteoriteShipCollisionEvent(eventId, nonUtc, sessionId, 1, idLow, default, fleetId, 0.5, pos, 50.0, false, 25));
        Assert.Throws<ArgumentException>(() => new MeteoriteShipCollisionEvent(eventId, nonUtc, sessionId, 1, idLow, shipId, default, 0.5, pos, 50.0, false, 25));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MeteoriteShipCollisionEvent(eventId, nonUtc, sessionId, 1, idLow, shipId, fleetId, -0.1, pos, 50.0, false, 25));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MeteoriteShipCollisionEvent(eventId, nonUtc, sessionId, 1, idLow, shipId, fleetId, 1.1, pos, 50.0, false, 25));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MeteoriteShipCollisionEvent(eventId, nonUtc, sessionId, 1, idLow, shipId, fleetId, double.NaN, pos, 50.0, false, 25));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MeteoriteShipCollisionEvent(eventId, nonUtc, sessionId, 1, idLow, shipId, fleetId, 0.5, pos, 0.0, false, 25));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MeteoriteShipCollisionEvent(eventId, nonUtc, sessionId, 1, idLow, shipId, fleetId, 0.5, pos, double.PositiveInfinity, false, 25));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MeteoriteShipCollisionEvent(eventId, nonUtc, sessionId, 1, idLow, shipId, fleetId, 0.5, pos, 50.0, false, 0));

        MeteoriteShipCollisionEvent shipCollisionEvent = new(eventId, nonUtc, sessionId, 0, idLow, shipId, fleetId, 0.0, pos, 50.0, false, 25);
        Assert.Equal(expectedUtc, shipCollisionEvent.OccurredAtUtc);
        Assert.Equal(shipCollisionEvent, JsonSerializer.Deserialize<MeteoriteShipCollisionEvent>(JsonSerializer.Serialize(shipCollisionEvent, strictOptions), strictOptions));

        // 7) MeteoriteMissileCollisionEvent validation + UTC normalization + JSON round-trip.
        Assert.Throws<ArgumentException>(() => new MeteoriteMissileCollisionEvent(Guid.Empty, nonUtc, sessionId, 1, idLow, missileId, fleetId, 0.5, pos));
        Assert.Throws<ArgumentException>(() => new MeteoriteMissileCollisionEvent(eventId, default, sessionId, 1, idLow, missileId, fleetId, 0.5, pos));
        Assert.Throws<ArgumentException>(() => new MeteoriteMissileCollisionEvent(eventId, nonUtc, default, 1, idLow, missileId, fleetId, 0.5, pos));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MeteoriteMissileCollisionEvent(eventId, nonUtc, sessionId, -1, idLow, missileId, fleetId, 0.5, pos));
        Assert.Throws<ArgumentException>(() => new MeteoriteMissileCollisionEvent(eventId, nonUtc, sessionId, 1, default, missileId, fleetId, 0.5, pos));
        Assert.Throws<ArgumentException>(() => new MeteoriteMissileCollisionEvent(eventId, nonUtc, sessionId, 1, idLow, default, fleetId, 0.5, pos));
        Assert.Throws<ArgumentException>(() => new MeteoriteMissileCollisionEvent(eventId, nonUtc, sessionId, 1, idLow, missileId, default, 0.5, pos));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MeteoriteMissileCollisionEvent(eventId, nonUtc, sessionId, 1, idLow, missileId, fleetId, -0.1, pos));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MeteoriteMissileCollisionEvent(eventId, nonUtc, sessionId, 1, idLow, missileId, fleetId, 1.1, pos));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MeteoriteMissileCollisionEvent(eventId, nonUtc, sessionId, 1, idLow, missileId, fleetId, double.NaN, pos));

        MeteoriteMissileCollisionEvent missileCollisionEvent = new(eventId, nonUtc, sessionId, 0, idLow, missileId, fleetId, 0.0, pos);
        Assert.Equal(expectedUtc, missileCollisionEvent.OccurredAtUtc);
        Assert.Equal(missileCollisionEvent, JsonSerializer.Deserialize<MeteoriteMissileCollisionEvent>(JsonSerializer.Serialize(missileCollisionEvent, strictOptions), strictOptions));
    }

    [Fact]
    public void BattleSession_WithMeteoriteRulePlugin_ShouldDestroyShipOnFatalImpactAndDamageOnNonFatalImpact()
    {
        FixedTimeProvider clock = new(BaseTimestamp);

        // Scenario A: Fatal meteorite impact (ImpactForce = 100 >= 80) destroys Fleet A's ship in BattleSession.
        (BattleSession fatalSession, MeteoriteRulePlugin fatalPlugin, ShipId fatalTargetShipId, PlayerId survivorPlayerId) =
            CreateDuelWithPreplacedMeteorite(
                clock,
                meteoriteStart: Vector2D.Create(10.0, 50.0).Value,
                meteoriteVelocity: Vector2D.Create(15.0, 0.0).Value,
                meteoriteRadius: 2.0,
                impactForce: 100.0);

        TickExecutionReport fatalTick = fatalSession.StepTick().Value;

        MeteoriteShipCollisionEvent fatalCollision = Assert.Single(fatalTick.TickEvents.OfType<MeteoriteShipCollisionEvent>());
        Assert.NotEqual(Guid.Empty, fatalCollision.EventId);
        Assert.Equal(BaseTimestamp, fatalCollision.OccurredAtUtc);
        Assert.Equal(fatalSession.Id, fatalCollision.SessionId);
        Assert.Equal(1, fatalCollision.TickNumber);
        Assert.False(fatalCollision.MeteoriteId.IsEmpty);
        Assert.True(fatalCollision.IsFatal);
        Assert.Equal(fatalTargetShipId, fatalCollision.ShipId);
        Assert.False(fatalCollision.FleetId.IsEmpty);
        Assert.InRange(fatalCollision.TimeOfImpact, 0.0, 1.0);
        Assert.True(Arena.Contains(fatalCollision.ContactPoint));
        Assert.Equal(100.0, fatalCollision.ImpactForce);
        Assert.Equal(150, fatalCollision.DamageQueued);
        Assert.Contains(fatalTick.TickEvents, static e => e is ShipDestroyedEvent);
        Assert.Contains(fatalTick.TickEvents, static e => e is MeteoriteDeactivatedEvent { Reason: MeteoriteDeactivationReason.ImpactedShip });

        Assert.Equal(BattleSessionStatus.Completed, fatalSession.Status);
        Assert.Equal(survivorPlayerId, fatalSession.Outcome.WinnerPlayerId);
        Assert.Equal(0, fatalPlugin.CaptureRadar(fatalTick.TickNumber).ActiveHazardCount);

        // Scenario B: Non-fatal meteorite impact (ImpactForce = 40 < 80) reduces shields by 20 without destroying the ship.
        (BattleSession nonFatalSession, _, ShipId damagedShipId, _) =
            CreateDuelWithPreplacedMeteorite(
                clock,
                meteoriteStart: Vector2D.Create(10.0, 50.0).Value,
                meteoriteVelocity: Vector2D.Create(15.0, 0.0).Value,
                meteoriteRadius: 2.0,
                impactForce: 40.0);

        TickExecutionReport nonFatalTick = nonFatalSession.StepTick().Value;

        MeteoriteShipCollisionEvent nonFatalCollision = Assert.Single(nonFatalTick.TickEvents.OfType<MeteoriteShipCollisionEvent>());
        Assert.False(nonFatalCollision.IsFatal);
        Assert.Equal(damagedShipId, nonFatalCollision.ShipId);
        Assert.Equal(20, nonFatalCollision.DamageQueued);
        Assert.DoesNotContain(nonFatalTick.TickEvents, static e => e is ShipDestroyedEvent);
        Assert.Equal(BattleSessionStatus.Running, nonFatalSession.Status);

        ShipTelemetry damagedTelemetry = nonFatalTick.RadarSnapshot.Fleets
            .SelectMany(static f => f.Ships)
            .Single(s => s.Id == damagedShipId);
        Assert.Equal(30, damagedTelemetry.Shield.Current);
        Assert.Equal(100, damagedTelemetry.Hull.Current);
    }

    [Fact]
    public void BattleSession_WithMeteoriteRulePlugin_ShouldInterceptMissileBeforeItHitsEnemyShip()
    {
        FixedTimeProvider clock = new(BaseTimestamp);

        // Baseline without MeteoriteRulePlugin (pure BattleCore): torpedo fired from x=10 hits enemy at x=40.
        (BattleSession baselineSession, ShipId baselineTargetId) = CreateMissileInterceptionDuel(clock, attachMeteoritePlugin: false);
        for (int tick = 0; tick < 4; tick++)
        {
            Assert.True(baselineSession.StepTick().IsSuccess);
        }

        ShipTelemetry baselineTarget = baselineSession.CaptureRadarSnapshot().Fleets
            .SelectMany(static f => f.Ships)
            .Single(s => s.Id == baselineTargetId);
        Assert.True(baselineTarget.Shield.Current < baselineTarget.Shield.Maximum);

        // With MeteoriteRulePlugin attached to RuleBus (0 edits in BattleCore): meteorite intercepts torpedo mid-flight.
        (BattleSession shieldedSession, ShipId shieldedTargetId) = CreateMissileInterceptionDuel(clock, attachMeteoritePlugin: true);
        List<IDomainEvent> allEvents = [];
        for (int tick = 0; tick < 4; tick++)
        {
            TickExecutionReport report = shieldedSession.StepTick().Value;
            allEvents.AddRange(report.TickEvents);
        }

        MeteoriteMissileCollisionEvent interception = Assert.Single(allEvents.OfType<MeteoriteMissileCollisionEvent>());
        Assert.NotEqual(Guid.Empty, interception.EventId);
        Assert.Equal(BaseTimestamp, interception.OccurredAtUtc);
        Assert.Equal(shieldedSession.Id, interception.SessionId);
        Assert.Equal(1, interception.TickNumber);
        Assert.False(interception.MeteoriteId.IsEmpty);
        Assert.False(interception.MissileId.IsEmpty);
        Assert.False(interception.MissileOwnerFleetId.IsEmpty);
        Assert.InRange(interception.TimeOfImpact, 0.0, 1.0);
        Assert.True(Arena.Contains(interception.ContactPoint));
        Assert.DoesNotContain(allEvents, static e => e is DirectHitRecordedEvent);

        ShipTelemetry shieldedTarget = shieldedSession.CaptureRadarSnapshot().Fleets
            .SelectMany(static f => f.Ships)
            .Single(s => s.Id == shieldedTargetId);
        Assert.Equal(shieldedTarget.Shield.Maximum, shieldedTarget.Shield.Current);
        Assert.Equal(shieldedTarget.Hull.Maximum, shieldedTarget.Hull.Current);
    }

    [Fact]
    public void BattleSession_WithMeteoriteRulePlugin_ShouldSpawnMoveAndReplayDeterministicallyWithSameSeed()
    {
        (IReadOnlyList<CosmicHazardsRadar> radarsA, IReadOnlyList<IDomainEvent> eventsA) = RunDeterministicMeteoriteSimulation(seed: 20261211);
        (IReadOnlyList<CosmicHazardsRadar> radarsB, IReadOnlyList<IDomainEvent> eventsB) = RunDeterministicMeteoriteSimulation(seed: 20261211);

        Assert.Equal(radarsA.Count, radarsB.Count);
        Assert.Equal(12, radarsA.Count);

        for (int i = 0; i < radarsA.Count; i++)
        {
            Assert.Equal(radarsA[i].TickNumber, radarsB[i].TickNumber);
            Assert.Equal(radarsA[i].ActiveHazardCount, radarsB[i].ActiveHazardCount);
            Assert.Equal(radarsA[i].ActiveMeteorites, radarsB[i].ActiveMeteorites);
        }

        MeteoriteSpawnedEvent[] spawnsA = eventsA.OfType<MeteoriteSpawnedEvent>().ToArray();
        MeteoriteSpawnedEvent[] spawnsB = eventsB.OfType<MeteoriteSpawnedEvent>().ToArray();
        Assert.Equal(4, spawnsA.Length);
        Assert.Equal([3, 6, 9, 12], spawnsA.Select(static s => s.TickNumber).ToArray());
        Assert.Equal(spawnsA.Length, spawnsB.Length);

        for (int i = 0; i < spawnsA.Length; i++)
        {
            Assert.NotEqual(Guid.Empty, spawnsA[i].EventId);
            Assert.Equal(BaseTimestamp, spawnsA[i].OccurredAtUtc);
            Assert.Equal(spawnsA[i].MeteoriteId, spawnsB[i].MeteoriteId);
            Assert.Equal(spawnsA[i].Position, spawnsB[i].Position);
            Assert.Equal(spawnsA[i].Velocity, spawnsB[i].Velocity);
            Assert.Equal(spawnsA[i].Radius, spawnsB[i].Radius);
            Assert.Equal(spawnsA[i].ImpactForce, spawnsB[i].ImpactForce);
        }

        // Verify V = const across every recorded MeteoriteMovedEvent.
        Dictionary<MeteoriteId, Vector2D> spawnedVelocityById = spawnsA.ToDictionary(static s => s.MeteoriteId, static s => s.Velocity);
        MeteoriteMovedEvent[] movesA = eventsA.OfType<MeteoriteMovedEvent>().ToArray();
        Assert.NotEmpty(movesA);
        foreach (MeteoriteMovedEvent move in movesA)
        {
            Assert.Equal(spawnedVelocityById[move.MeteoriteId], move.Velocity);
            Assert.Equal(move.PreviousPosition.Add(move.Velocity), move.NewPosition);
        }

        // Fast meteorites crossing the 40x40 sector must trigger OutOfBounds deactivation cleanly.
        Assert.Contains(eventsA, static e => e is MeteoriteDeactivatedEvent { Reason: MeteoriteDeactivationReason.OutOfBounds });
    }

    private static (IReadOnlyList<CosmicHazardsRadar> Radars, IReadOnlyList<IDomainEvent> Events) RunDeterministicMeteoriteSimulation(int seed)
    {
        FixedTimeProvider clock = new(BaseTimestamp);
        SectorBounds compactBounds = SectorBounds.CreateFromSize(40.0, 40.0).Value;
        MeteoriteSpawnConfig spawnConfig = MeteoriteSpawnConfig.Create(
            spawnIntervalTicks: 3,
            maxActiveMeteorites: 6,
            minSpeed: 8.0,
            maxSpeed: 12.0,
            minRadius: 0.5,
            maxRadius: 1.0,
            minImpactForce: 20.0,
            maxImpactForce: 50.0).Value;

        MeteoriteCluster cluster = new(clock);
        BoundaryMeteoriteSpawner spawner = BoundaryMeteoriteSpawner.Create(spawnConfig).Value;
        ThresholdMeteoriteImpactPolicy impactPolicy = ThresholdMeteoriteImpactPolicy.CreateDefault();
        MeteoriteRulePlugin plugin = MeteoriteRulePlugin.Create(cluster, spawner, impactPolicy).Value;

        RuleBusBuilder busBuilder = new(clock);
        _ = busBuilder.AddPlugin(plugin);
        RuleBus ruleBus = busBuilder.Build().Value;

        FleetId fleetAId = FleetId.Parse("11111111-0000-0000-0000-000000000001");
        FleetId fleetBId = FleetId.Parse("22222222-0000-0000-0000-000000000002");
        PlayerId playerAId = PlayerId.Parse("aaaaaaaa-0000-0000-0000-000000000001");
        PlayerId playerBId = PlayerId.Parse("bbbbbbbb-0000-0000-0000-000000000002");
        ShipId shipAId = ShipId.Parse("cccccccc-0000-0000-0000-000000000001");
        ShipId shipBId = ShipId.Parse("dddddddd-0000-0000-0000-000000000002");

        ShipClass corvette = CreateShipClass(shield: 500, hull: 1000, hitboxRadius: 0.5);
        FleetComposition compA = BuildSingleShipComposition(fleetAId, playerAId, shipAId, corvette, Vector2D.Create(2.0, 2.0).Value, DiscreteAngle.Create(0).Value, compactBounds);
        FleetComposition compB = BuildSingleShipComposition(fleetBId, playerBId, shipBId, corvette, Vector2D.Create(38.0, 38.0).Value, DiscreteAngle.Create(4).Value, compactBounds);

        BattleSessionConfig config = BattleSessionConfig.Create(
            SessionId.Parse("eeeeeeee-0000-0000-0000-000000000001"),
            SeasonId.Create("season-2026"),
            compactBounds,
            maxTicks: 20,
            seed: seed,
            isRated: true).Value;

        BattleSessionPolicies policies = new() { RulePipeline = ruleBus };
        BattleSession session = BattleSession.Create(
            config,
            new BattleFleetParticipant(compA, new IdleBot()),
            new BattleFleetParticipant(compB, new IdleBot()),
            CreateWeaponCatalog(clock),
            clock,
            policies);

        List<CosmicHazardsRadar> radars = [];
        List<IDomainEvent> allEvents = [];
        for (int tick = 0; tick < 12; tick++)
        {
            TickExecutionReport report = session.StepTick().Value;
            radars.Add(plugin.CaptureRadar(report.TickNumber));
            allEvents.AddRange(report.TickEvents);
        }

        return (radars, allEvents);
    }

    private static (BattleSession Session, MeteoriteRulePlugin Plugin, ShipId TargetShipId, PlayerId SurvivorPlayerId)
        CreateDuelWithPreplacedMeteorite(
            TimeProvider clock,
            Vector2D meteoriteStart,
            Vector2D meteoriteVelocity,
            double meteoriteRadius,
            double impactForce)
    {
        MeteoriteCluster cluster = new(clock);
        MeteoriteEntity rock = MeteoriteEntity.Create(
            MeteoriteId.New(),
            meteoriteStart,
            meteoriteVelocity,
            meteoriteRadius,
            impactForce,
            spawnedAtTick: 0,
            clock).Value;
        Assert.True(cluster.AddMeteorite(rock).IsSuccess);
        cluster.ClearDomainEvents();

        StubMeteoriteSpawner neverSpawner = new(
            shouldSpawn: false,
            spawnFunc: static (_, _, _, _, _) => DomainResult.Failure<MeteoriteEntity>("Never", "Never"));
        ThresholdMeteoriteImpactPolicy impactPolicy = ThresholdMeteoriteImpactPolicy.CreateDefault();
        MeteoriteRulePlugin plugin = MeteoriteRulePlugin.Create(cluster, neverSpawner, impactPolicy).Value;

        RuleBusBuilder busBuilder = new(clock);
        _ = busBuilder.AddPlugin(plugin);
        RuleBus ruleBus = busBuilder.Build().Value;

        FleetId fleetAId = FleetId.Parse("11111111-0000-0000-0000-000000000001");
        FleetId fleetBId = FleetId.Parse("22222222-0000-0000-0000-000000000002");
        PlayerId playerAId = PlayerId.Parse("aaaaaaaa-0000-0000-0000-000000000001");
        PlayerId playerBId = PlayerId.Parse("bbbbbbbb-0000-0000-0000-000000000002");
        ShipId shipAId = ShipId.Parse("cccccccc-0000-0000-0000-000000000001");
        ShipId shipBId = ShipId.Parse("dddddddd-0000-0000-0000-000000000002");

        ShipClass corvette = CreateShipClass(shield: 50, hull: 100, hitboxRadius: 2.0);
        FleetComposition compA = BuildSingleShipComposition(fleetAId, playerAId, shipAId, corvette, Vector2D.Create(20.0, 50.0).Value, DiscreteAngle.Create(0).Value, Arena);
        FleetComposition compB = BuildSingleShipComposition(fleetBId, playerBId, shipBId, corvette, Vector2D.Create(80.0, 50.0).Value, DiscreteAngle.Create(4).Value, Arena);

        BattleSessionConfig config = BattleSessionConfig.Create(
            SessionId.New(),
            SeasonId.Create("season-2026"),
            Arena,
            maxTicks: 10,
            seed: 7,
            isRated: true).Value;

        BattleSessionPolicies policies = new() { RulePipeline = ruleBus };
        BattleSession session = BattleSession.Create(
            config,
            new BattleFleetParticipant(compA, new IdleBot()),
            new BattleFleetParticipant(compB, new IdleBot()),
            CreateWeaponCatalog(clock),
            clock,
            policies);

        return (session, plugin, shipAId, playerBId);
    }

    private static (BattleSession Session, ShipId TargetShipId) CreateMissileInterceptionDuel(
        TimeProvider clock,
        bool attachMeteoritePlugin)
    {
        IRuleExecutionPipeline pipeline = new NoOpRuleExecutionPipeline();

        if (attachMeteoritePlugin)
        {
            MeteoriteCluster cluster = new(clock);
            // Torpedo moves from (10, 50) to (20, 50) on tick 1; meteorite crosses from (15, 45) to (15, 55) on tick 1.
            MeteoriteEntity interceptorRock = MeteoriteEntity.Create(
                MeteoriteId.New(),
                Vector2D.Create(15.0, 45.0).Value,
                Vector2D.Create(0.0, 10.0).Value,
                radius: 2.0,
                impactForce: 60.0,
                spawnedAtTick: 0,
                clock).Value;
            Assert.True(cluster.AddMeteorite(interceptorRock).IsSuccess);
            cluster.ClearDomainEvents();

            StubMeteoriteSpawner neverSpawner = new(
                shouldSpawn: false,
                spawnFunc: static (_, _, _, _, _) => DomainResult.Failure<MeteoriteEntity>("Never", "Never"));
            MeteoriteRulePlugin plugin = MeteoriteRulePlugin.Create(
                cluster,
                neverSpawner,
                ThresholdMeteoriteImpactPolicy.CreateDefault()).Value;

            RuleBusBuilder busBuilder = new(clock);
            _ = busBuilder.AddPlugin(plugin);
            pipeline = busBuilder.Build().Value;
        }

        FleetId fleetAId = FleetId.Parse("11111111-0000-0000-0000-000000000001");
        FleetId fleetBId = FleetId.Parse("22222222-0000-0000-0000-000000000002");
        PlayerId playerAId = PlayerId.Parse("aaaaaaaa-0000-0000-0000-000000000001");
        PlayerId playerBId = PlayerId.Parse("bbbbbbbb-0000-0000-0000-000000000002");
        ShipId shooterId = ShipId.Parse("cccccccc-0000-0000-0000-000000000001");
        ShipId targetId = ShipId.Parse("dddddddd-0000-0000-0000-000000000002");

        ShipClass corvette = CreateShipClass(shield: 50, hull: 100, hitboxRadius: 2.0);
        FleetComposition compA = BuildSingleShipComposition(fleetAId, playerAId, shooterId, corvette, Vector2D.Create(10.0, 50.0).Value, DiscreteAngle.Create(0).Value, Arena);
        FleetComposition compB = BuildSingleShipComposition(fleetBId, playerBId, targetId, corvette, Vector2D.Create(40.0, 50.0).Value, DiscreteAngle.Create(4).Value, Arena);

        BattleSessionConfig config = BattleSessionConfig.Create(
            SessionId.New(),
            SeasonId.Create("season-2026"),
            Arena,
            maxTicks: 10,
            seed: 99,
            isRated: true).Value;

        BattleSessionPolicies policies = new() { RulePipeline = pipeline };
        BattleSession session = BattleSession.Create(
            config,
            new BattleFleetParticipant(compA, new FireOnceBot(shooterId, TorpedoId)),
            new BattleFleetParticipant(compB, new IdleBot()),
            CreateWeaponCatalog(clock),
            clock,
            policies);

        return (session, targetId);
    }

    [Fact]
    public void ThresholdMeteoriteImpactPolicy_ShouldValidateAndApplyFatalDamageMultiplier()
    {
        FixedTimeProvider clock = new(BaseTimestamp);

        Assert.Equal(
            "MeteoriteImpactPolicy.InvalidFatalDamageMultiplier",
            ThresholdMeteoriteImpactPolicy.Create(80.0, 0.5, fatalDamageMultiplier: 0.9).Error!.Code);
        Assert.Equal(
            "MeteoriteImpactPolicy.InvalidFatalDamageMultiplier",
            ThresholdMeteoriteImpactPolicy.Create(80.0, 0.5, fatalDamageMultiplier: double.NaN).Error!.Code);

        ThresholdMeteoriteImpactPolicy armoredFatalPolicy = ThresholdMeteoriteImpactPolicy.Create(
            fatalImpactForceThreshold: 80.0,
            nonFatalDamageMultiplier: 0.5,
            fatalDamageMultiplier: 2.0).Value;
        Assert.Equal(2.0, armoredFatalPolicy.FatalDamageMultiplier);

        ShipClass cruiser = ShipClass.Create(
            ShipClassId.Create("heavy"),
            "Heavy",
            maxHull: 100,
            maxShield: 50,
            speed: 5.0,
            hitboxRadius: 3.0,
            baseFuelCapacity: 20,
            baseAmmoCapacity: 10).Value.Publish().Value;
        SpaceShip ship = SpaceShip.Create(
            ShipId.New(),
            FleetId.New(),
            cruiser,
            Vector2D.Create(50.0, 50.0).Value,
            DiscreteAngle.Create(0, 8).Value,
            clock).Value;
        MeteoriteEntity fatalRock = MeteoriteEntity.Create(
            MeteoriteId.New(),
            Vector2D.Create(50.0, 50.0).Value,
            Vector2D.Create(1.0, 0.0).Value,
            radius: 3.0,
            impactForce: 95.0,
            1,
            clock).Value;

        MeteoriteShipImpactOutcome outcome = armoredFatalPolicy.EvaluateShipImpact(fatalRock, ship);
        Assert.True(outcome.IsFatal);
        Assert.Equal(300, outcome.RawDamage);
    }

    [Fact]
    public void MeteoriteTickPhaseHook_ShouldRespectGlobalChronologicalTimeOfImpactAgainstScheduledShipHits()
    {
        FixedTimeProvider clock = new(BaseTimestamp);
        MeteoriteCluster cluster = new(clock);
        MeteoriteId meteorId = MeteoriteId.New();
        StubMeteoriteSpawner spawner = new(
            shouldSpawn: true,
            (id, _, tick, _, tp) => MeteoriteEntity.Create(
                id,
                Vector2D.Create(20.0, 50.0).Value,
                Vector2D.Create(0.0, 0.1).Value,
                radius: 2.0,
                impactForce: 50.0,
                tick,
                tp));
        MeteoriteRulePlugin plugin = MeteoriteRulePlugin.Create(
            cluster,
            spawner,
            ThresholdMeteoriteImpactPolicy.CreateDefault()).Value;

        // Tick 1: spawn meteorite at (20, 50)
        StubTickPhaseContext startCtx = new(TickPhase.TickStart, 1, Arena, [], [], []);
        plugin.TickPhaseHook!.OnTickPhase(startCtx);
        StubTickPhaseContext moveCtx = new(TickPhase.EnvironmentMovement, 1, Arena, [], [], []);
        plugin.TickPhaseHook.OnTickPhase(moveCtx);

        // Missile A travels (10, 50) -> (40, 50): hits meteorite at x=18 (t ~ 0.27), scheduled ship hit at t = 0.80 -> INTERCEPTED!
        MissileId missileEarlyMeteor = MissileId.New();
        MissileTickTrajectory trajEarlyMeteor = new(
            missileEarlyMeteor,
            FleetId.New(),
            SweptCircle.Create(Vector2D.Create(10.0, 50.0).Value, Vector2D.Create(40.0, 50.0).Value, 1.0).Value);

        // Missile B travels (10, 50) -> (40, 50): scheduled ship hit at t = 0.10 BEFORE meteorite (t ~ 0.27) -> NOT intercepted!
        MissileId missileEarlyShip = MissileId.New();
        MissileTickTrajectory trajEarlyShip = new(
            missileEarlyShip,
            FleetId.New(),
            SweptCircle.Create(Vector2D.Create(10.0, 50.0).Value, Vector2D.Create(40.0, 50.0).Value, 1.0).Value);

        Dictionary<MissileId, double> scheduledImpacts = new()
        {
            [missileEarlyMeteor] = 0.80,
            [missileEarlyShip] = 0.10,
        };

        StubTickPhaseContext collCtx = new(
            TickPhase.CollisionResolution,
            1,
            Arena,
            [],
            [],
            [trajEarlyMeteor, trajEarlyShip],
            scheduledMissileImpacts: scheduledImpacts);
        plugin.TickPhaseHook.OnTickPhase(collCtx);

        Assert.Contains(missileEarlyMeteor, collCtx.DeactivatedMissiles);
        Assert.DoesNotContain(missileEarlyShip, collCtx.DeactivatedMissiles);
    }

    private static ShipClass CreateShipClass(int shield, int hull, double hitboxRadius)
    {
        ShipClass shipClass = ShipClass.Create(
            ShipClassId.Create("corvette"),
            "Corvette",
            maxHull: hull,
            maxShield: shield,
            speed: 5.0,
            hitboxRadius: hitboxRadius,
            baseFuelCapacity: 20,
            baseAmmoCapacity: 5).Value;
        return shipClass.Publish().Value;
    }

    private static SpaceShip CreateShip(
        ShipId shipId,
        FleetId fleetId,
        Vector2D position,
        TimeProvider clock,
        int shield,
        int hull)
    {
        ShipClass shipClass = CreateShipClass(shield, hull, hitboxRadius: 2.0);
        return SpaceShip.Create(shipId, fleetId, shipClass, position, DiscreteAngle.Create(0).Value, clock).Value;
    }

    private static FleetAggregate CreateSingleShipFleet(
        FleetId fleetId,
        PlayerId playerId,
        ShipId shipId,
        Vector2D position,
        TimeProvider clock)
    {
        ShipClass corvette = CreateShipClass(shield: 50, hull: 100, hitboxRadius: 2.0);
        FleetComposition composition = BuildSingleShipComposition(
            fleetId, playerId, shipId, corvette, position, DiscreteAngle.Create(0).Value, Arena);
        return composition.CreateFleet(clock);
    }

    private static FleetAggregate CreateMultiShipFleet(
        FleetId fleetId,
        PlayerId playerId,
        (ShipId ShipId, Vector2D Position)[] placements,
        TimeProvider clock)
    {
        ShipClass corvette = CreateShipClass(shield: 50, hull: 100, hitboxRadius: 1.0);
        FleetCompositionBuilder builder = new();
        _ = builder.ForFleet(fleetId, playerId).WithinBounds(Arena);
        for (int i = 0; i < placements.Length; i++)
        {
            _ = builder.AddShip(placements[i].ShipId, corvette, placements[i].Position, DiscreteAngle.Create(0).Value);
        }

        return builder.Build().Value.CreateFleet(clock);
    }

    private static FleetComposition BuildSingleShipComposition(
        FleetId fleetId,
        PlayerId playerId,
        ShipId shipId,
        ShipClass shipClass,
        Vector2D position,
        DiscreteAngle heading,
        SectorBounds bounds)
    {
        FleetCompositionBuilder builder = new();
        _ = builder
            .ForFleet(fleetId, playerId)
            .WithinBounds(bounds)
            .AddShip(shipId, shipClass, position, heading);
        return builder.Build().Value;
    }

    private static WeaponCatalog CreateWeaponCatalog(TimeProvider clock)
    {
        WeaponCatalog catalog = new(clock);
        WeaponType torpedo = WeaponType.Create(
            TorpedoId,
            "Torpedo",
            damage: 25,
            missileSpeed: 10.0,
            blastRadius: 1.5,
            cooldownTicks: 1).Value;
        Assert.True(catalog.RegisterAndPublish(torpedo).IsSuccess);
        return catalog;
    }

    private sealed class IdleBot : IBotCommandSource
    {
        public IReadOnlyList<IBattleCommand> GetCommands(BotDecisionContext context)
        {
            return [];
        }
    }

    private sealed class FireOnceBot : IBotCommandSource
    {
        private readonly ShipId _shipId;
        private readonly WeaponTypeId _weaponTypeId;

        public FireOnceBot(ShipId shipId, WeaponTypeId weaponTypeId)
        {
            _shipId = shipId;
            _weaponTypeId = weaponTypeId;
        }

        public IReadOnlyList<IBattleCommand> GetCommands(BotDecisionContext context)
        {
            return context.TickNumber == 1
                ? [LaunchMissileCommand.Create(_shipId, _weaponTypeId).Value]
                : [];
        }
    }

    private sealed class StubMeteoriteSpawner : IMeteoriteSpawner
    {
        private readonly bool _shouldSpawn;
        private readonly Func<MeteoriteId, SectorBounds, int, IRandomSource, TimeProvider, DomainResult<MeteoriteEntity>> _spawnFunc;

        public StubMeteoriteSpawner(
            bool shouldSpawn,
            Func<MeteoriteId, SectorBounds, int, IRandomSource, TimeProvider, DomainResult<MeteoriteEntity>> spawnFunc)
        {
            _shouldSpawn = shouldSpawn;
            _spawnFunc = spawnFunc;
        }

        public bool ShouldSpawn(int tickNumber, int activeMeteoriteCount)
        {
            return _shouldSpawn;
        }

        public DomainResult<MeteoriteEntity> Spawn(
            MeteoriteId meteoriteId,
            SectorBounds sectorBounds,
            int tickNumber,
            IRandomSource randomSource,
            TimeProvider timeProvider)
        {
            return _spawnFunc(meteoriteId, sectorBounds, tickNumber, randomSource, timeProvider);
        }
    }

    private sealed class StubTickPhaseContext : ITickPhaseContext
    {
        private readonly List<IDomainEvent> _recordedEvents = [];
        private readonly List<MissileId> _deactivatedMissiles = [];
        private readonly IReadOnlyDictionary<MissileId, double>? _scheduledMissileImpacts;
        private readonly bool _failDeactivateMissile;
        private readonly bool _failQueueShipDamage;

        public StubTickPhaseContext(
            TickPhase phase,
            int tickNumber,
            SectorBounds sectorBounds,
            IReadOnlyList<FleetAggregate> fleets,
            IReadOnlyList<ShipTickTrajectory> shipTrajectories,
            IReadOnlyList<MissileTickTrajectory> missileTrajectories,
            bool failDeactivateMissile = false,
            bool failQueueShipDamage = false,
            IReadOnlyDictionary<MissileId, double>? scheduledMissileImpacts = null)
        {
            SessionId = SessionId.New();
            TickNumber = tickNumber;
            Phase = phase;
            SectorBounds = sectorBounds;
            OccurredAtUtc = BaseTimestamp;
            RandomSource = new SeededRandomSource(1);
            CollisionDetector = new ContinuousCollisionDetector();
            Fleets = fleets;
            ShipTrajectories = shipTrajectories;
            MissileTrajectories = missileTrajectories;
            _failDeactivateMissile = failDeactivateMissile;
            _failQueueShipDamage = failQueueShipDamage;
            _scheduledMissileImpacts = scheduledMissileImpacts;
        }

        public SessionId SessionId { get; }

        public int TickNumber { get; }

        public TickPhase Phase { get; }

        public SectorBounds SectorBounds { get; }

        public DateTimeOffset OccurredAtUtc { get; }

        public IRandomSource RandomSource { get; }

        public ICollisionDetector CollisionDetector { get; }

        public IReadOnlyList<FleetAggregate> Fleets { get; }

        public IReadOnlyList<ShipTickTrajectory> ShipTrajectories { get; }

        public IReadOnlyList<MissileTickTrajectory> MissileTrajectories { get; }

        public List<IDomainEvent> RecordedEvents => _recordedEvents;

        public List<MissileId> DeactivatedMissiles => _deactivatedMissiles;

        public bool TryGetScheduledMissileImpactTime(MissileId missileId, out double timeOfImpact)
        {
            if (_scheduledMissileImpacts is not null
                && _scheduledMissileImpacts.TryGetValue(missileId, out timeOfImpact))
            {
                return true;
            }

            timeOfImpact = default;
            return false;
        }

        public DomainResult QueueShipDamage(ShipId shipId, int rawDamage)
        {
            return _failQueueShipDamage
                ? DomainResult.Failure("TickPhase.ShipNotAvailable", "Simulated ship damage failure.")
                : DomainResult.Success();
        }

        public DomainResult DeactivateMissile(MissileId missileId, MissileDeactivationReason reason)
        {
            if (_failDeactivateMissile)
            {
                return DomainResult.Failure("TickPhase.MissileNotAvailable", "Simulated missile deactivation failure.");
            }

            _deactivatedMissiles.Add(missileId);
            return DomainResult.Success();
        }

        public void RecordDomainEvent(IDomainEvent domainEvent)
        {
            _recordedEvents.Add(domainEvent);
        }
    }
}
