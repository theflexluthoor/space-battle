using System.Text.Json;
using SpaceBattle.BattleCore.Catalogs;
using SpaceBattle.BattleCore.Entities;
using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Tests;

public sealed class FleetAndCompositionTests
{
    private static readonly DateTimeOffset BaseTimestamp = new(2026, 12, 4, 12, 0, 0, TimeSpan.FromHours(3));

    private static ShipClass CreatePublishedShipClass(double hitboxRadius = 2.0, int hull = 50, int shield = 10)
    {
        ShipClass shipClass = ShipClass.Create(
            ShipClassId.Create("frigate"),
            "Frigate",
            maxHull: hull,
            maxShield: shield,
            speed: 5.0,
            hitboxRadius,
            baseFuelCapacity: 100,
            baseAmmoCapacity: 10).Value;
        return shipClass.Publish().Value;
    }

    [Fact]
    public void FleetAggregate_CreateValidation_ShouldEnforceAllInvariants()
    {
        FixedTimeProvider clock = new(BaseTimestamp);
        FleetId fleetId = FleetId.New();
        PlayerId playerId = PlayerId.New();
        ShipClass shipClass = CreatePublishedShipClass();
        DiscreteAngle heading = DiscreteAngle.Create(0).Value;

        SpaceShip ship = SpaceShip.Create(ShipId.New(), fleetId, shipClass, Vector2D.Zero, heading, clock).Value;
        SpaceShip foreignShip = SpaceShip.Create(ShipId.New(), FleetId.New(), shipClass, Vector2D.Zero, heading, clock).Value;
        SpaceShip deadShip = SpaceShip.Create(ShipId.New(), fleetId, shipClass, Vector2D.Zero, heading, clock).Value;
        _ = deadShip.ApplyDamage(100);

        Assert.Throws<ArgumentNullException>(() => FleetAggregate.Create(fleetId, playerId, null!, clock));
        Assert.Throws<ArgumentNullException>(() => FleetAggregate.Create(fleetId, playerId, [ship], null!));

        Assert.Equal("Fleet.EmptyId", FleetAggregate.Create(default, playerId, [ship], clock).Error!.Code);
        Assert.Equal("Fleet.EmptyPlayerId", FleetAggregate.Create(fleetId, default, [ship], clock).Error!.Code);
        Assert.Equal("Fleet.NullShip", FleetAggregate.Create(fleetId, playerId, [null!], clock).Error!.Code);
        Assert.Equal("Fleet.ForeignShip", FleetAggregate.Create(fleetId, playerId, [foreignShip], clock).Error!.Code);
        Assert.Equal("Fleet.DuplicateShipId", FleetAggregate.Create(fleetId, playerId, [ship, ship], clock).Error!.Code);
        Assert.Equal("Fleet.EmptyShips", FleetAggregate.Create(fleetId, playerId, [], clock).Error!.Code);
        Assert.Equal("Fleet.NoAliveShips", FleetAggregate.Create(fleetId, playerId, [deadShip], clock).Error!.Code);
    }

    [Fact]
    public void FleetAggregate_DamageTrackingImmutabilityAndDestructionEvent_ShouldEmitOnce()
    {
        FixedTimeProvider clock = new(BaseTimestamp);
        FleetId fleetId = FleetId.New();
        PlayerId playerId = PlayerId.New();
        ShipClass shipClass = CreatePublishedShipClass(hull: 50, shield: 10);
        DiscreteAngle heading = DiscreteAngle.Create(0).Value;

        ShipId idHigh = ShipId.Parse("ffffffff-ffff-ffff-ffff-ffffffffffff");
        ShipId idLow = ShipId.Parse("00000000-0000-0000-0000-000000000001");

        SpaceShip shipHigh = SpaceShip.Create(idHigh, fleetId, shipClass, Vector2D.Create(10, 10).Value, heading, clock).Value;
        SpaceShip shipLow = SpaceShip.Create(idLow, fleetId, shipClass, Vector2D.Create(30, 10).Value, heading, clock).Value;

        FleetAggregate fleet = FleetAggregate.Create(fleetId, playerId, [shipHigh, shipLow], clock).Value;

        Assert.Equal(fleetId, fleet.Id);
        Assert.Equal(playerId, fleet.PlayerId);
        Assert.Equal([idLow, idHigh], fleet.Ships.Select(static s => s.Id).ToArray());
        Assert.Throws<NotSupportedException>(() => ((IList<SpaceShip>)fleet.Ships)[0] = shipHigh);
        Assert.Equal(2, fleet.AliveShipCount);
        Assert.False(fleet.IsDestroyed);
        Assert.True(fleet.TryGetShip(idLow, out SpaceShip? found));
        Assert.Same(shipLow, found);
        Assert.False(fleet.TryGetShip(ShipId.New(), out _));

        string fleetJson = JsonSerializer.Serialize(fleet);
        Assert.DoesNotContain("DomainEvents", fleetJson, StringComparison.Ordinal);
        Assert.DoesNotContain("AliveShipCount", fleetJson, StringComparison.Ordinal);
        Assert.DoesNotContain("IsDestroyed", fleetJson, StringComparison.Ordinal);

        Assert.Equal("Fleet.ShipNotFound", fleet.ApplyDamageToShip(ShipId.New(), 10).Error!.Code);
        Assert.Equal("Fleet.ShipNotFound", fleet.ApplyDamageToShip(ShipId.New(), 5, 5).Error!.Code);
        Assert.Equal("SpaceShip.InvalidDamage", fleet.ApplyDamageToShip(idLow, -5).Error!.Code);
        Assert.Equal("SpaceShip.InvalidDamage", fleet.ApplyDamageToShip(idLow, -1, 0).Error!.Code);

        // Destroy first ship using raw damage
        Assert.True(fleet.ApplyDamageToShip(idLow, 60).IsSuccess);
        Assert.Equal(1, fleet.AliveShipCount);
        Assert.False(fleet.IsDestroyed);
        Assert.Equal([idHigh], fleet.GetAliveShips().Select(static s => s.Id).ToArray());
        Assert.Empty(fleet.DomainEvents);

        // Destroy second ship using explicit split damage -> fleet destroyed event emitted once
        Assert.True(fleet.ApplyDamageToShip(idHigh, 10, 50).IsSuccess);
        Assert.Equal(0, fleet.AliveShipCount);
        Assert.True(fleet.IsDestroyed);
        Assert.Empty(fleet.GetAliveShips());

        IReadOnlyList<IDomainEvent> snapshot = fleet.DomainEvents;
        FleetDestroyedEvent destroyedEvent = Assert.Single(snapshot.OfType<FleetDestroyedEvent>());
        Assert.Equal(fleetId, destroyedEvent.FleetId);
        Assert.Equal(playerId, destroyedEvent.PlayerId);

        // Calling EvaluateStatus again (before or after ClearDomainEvents) must not emit duplicate event
        Assert.False(fleet.EvaluateStatus());
        fleet.ClearDomainEvents();
        Assert.Empty(fleet.DomainEvents);
        Assert.Single(snapshot);
        Assert.False(fleet.EvaluateStatus());
        Assert.Empty(fleet.DomainEvents);

        // Direct ship destruction followed by EvaluateStatus must emit FleetDestroyedEvent once
        SpaceShip soloShip = SpaceShip.Create(ShipId.New(), fleetId, shipClass, Vector2D.Zero, heading, clock).Value;
        FleetAggregate soloFleet = FleetAggregate.Create(fleetId, playerId, [soloShip], clock).Value;
        Assert.True(soloShip.ApplyDamage(60).IsSuccess);
        Assert.True(soloFleet.EvaluateStatus());
        Assert.Single(soloFleet.DomainEvents.OfType<FleetDestroyedEvent>());
    }

    [Fact]
    public void FleetCompositionBuilder_ValidComposition_ShouldBuildBeImmutableAndIsolateFutureMutations()
    {
        FixedTimeProvider clock = new(BaseTimestamp);
        SectorBounds bounds = SectorBounds.CreateFromSize(100.0, 100.0).Value;
        ShipClass shipClass = CreatePublishedShipClass(hitboxRadius: 5.0);
        DiscreteAngle heading = DiscreteAngle.Create(0).Value;
        FleetId fleetId = FleetId.New();
        PlayerId playerId = PlayerId.New();

        ShipId idB = ShipId.Parse("00000000-0000-0000-0000-000000000002");
        ShipId idA = ShipId.Parse("00000000-0000-0000-0000-000000000001");

        // Verify Builder interface omits Build/GetResult (PRAC05 / LEC07 LSP rule)
        Assert.Null(typeof(IFleetCompositionBuilder).GetMethod("Build"));
        Assert.Null(typeof(IFleetCompositionBuilder).GetMethod("GetResult"));

        FleetCompositionBuilder builder = new();
        Assert.IsAssignableFrom<IFleetCompositionBuilder>(builder);

        // Touching hitboxes exactly at distance == r1 + r2 (10.0) are non-overlapping
        _ = builder
            .ForFleet(fleetId, playerId)
            .WithinBounds(bounds)
            .AddShip(idB, shipClass, Vector2D.Create(20.0, 10.0).Value, heading)
            .AddShip(idA, shipClass, Vector2D.Create(10.0, 10.0).Value, heading);

        DomainResult<FleetComposition> built = builder.Build();
        Assert.True(built.IsSuccess);

        FleetComposition composition = built.Value;
        Assert.Equal(fleetId, composition.FleetId);
        Assert.Equal(playerId, composition.PlayerId);
        Assert.Equal(bounds, composition.SectorBounds);
        Assert.Equal([idA, idB], composition.Placements.Select(static p => p.ShipId).ToArray());
        Assert.Throws<NotSupportedException>(() => ((IList<ShipPlacement>)composition.Placements).Clear());

        // Further builder calls must not mutate already built FleetComposition
        _ = builder.AddShip(ShipId.New(), shipClass, Vector2D.Create(80.0, 80.0).Value, heading);
        Assert.Equal(2, composition.Placements.Count);

        // ShipPlacement JSON round-trip check
        ShipPlacement placement = composition.Placements[0];
        ShipPlacement? restoredPlacement = JsonSerializer.Deserialize<ShipPlacement>(JsonSerializer.Serialize(placement));
        Assert.NotNull(restoredPlacement);
        Assert.Equal(placement.ShipId, restoredPlacement.ShipId);
        Assert.Equal(placement.ShipClass.Id, restoredPlacement.ShipClass.Id);
        Assert.Equal(placement.Position, restoredPlacement.Position);
        Assert.Equal(placement.Heading, restoredPlacement.Heading);

        Assert.Throws<ArgumentNullException>(() => composition.CreateFleet(null!));

        FleetAggregate fleet = composition.CreateFleet(clock);
        Assert.Equal(2, fleet.AliveShipCount);
        Assert.Equal([idA, idB], fleet.Ships.Select(static s => s.Id).ToArray());
    }

    [Fact]
    public void FleetCompositionBuilder_InvalidConfigurations_ShouldFailWithSpecificCodes()
    {
        SectorBounds bounds = SectorBounds.CreateFromSize(100.0, 100.0).Value;
        ShipClass published = CreatePublishedShipClass(hitboxRadius: 5.0);
        ShipClass draft = ShipClass.Create(ShipClassId.Create("draft"), "Draft", 50, 0, 4.0, 2.0, 10, 2).Value;
        DiscreteAngle heading = DiscreteAngle.Create(0).Value;
        FleetId fleetId = FleetId.New();
        PlayerId playerId = PlayerId.New();
        ShipId shipId = ShipId.New();

        // Missing fleetId / playerId / bounds / ships
        Assert.Equal("FleetComposition.EmptyFleetId", new FleetCompositionBuilder().Build().Error!.Code);

        FleetCompositionBuilder noPlayer = new();
        noPlayer.ForFleet(fleetId, default);
        Assert.Equal("FleetComposition.EmptyPlayerId", noPlayer.Build().Error!.Code);

        FleetCompositionBuilder noBounds = new();
        noBounds.ForFleet(fleetId, playerId);
        Assert.Equal("FleetComposition.InvalidBounds", noBounds.Build().Error!.Code);

        FleetCompositionBuilder noShips = new();
        noShips.ForFleet(fleetId, playerId).WithinBounds(bounds);
        Assert.Equal("FleetComposition.EmptyFleet", noShips.Build().Error!.Code);

        // Empty ship id
        FleetCompositionBuilder emptyShipId = new();
        emptyShipId.ForFleet(fleetId, playerId).WithinBounds(bounds)
            .AddShip(default, published, Vector2D.Create(20, 20).Value, heading);
        Assert.Equal("FleetComposition.EmptyShipId", emptyShipId.Build().Error!.Code);

        // Duplicate ship id
        FleetCompositionBuilder duplicateShip = new();
        duplicateShip.ForFleet(fleetId, playerId).WithinBounds(bounds)
            .AddShip(shipId, published, Vector2D.Create(20, 20).Value, heading)
            .AddShip(shipId, published, Vector2D.Create(50, 50).Value, heading);
        Assert.Equal("FleetComposition.DuplicateShipId", duplicateShip.Build().Error!.Code);

        // Null / draft ship class
        FleetCompositionBuilder nullClass = new();
        nullClass.ForFleet(fleetId, playerId).WithinBounds(bounds)
            .AddShip(shipId, null!, Vector2D.Create(20, 20).Value, heading);
        Assert.Equal("FleetComposition.UnpublishedShipClass", nullClass.Build().Error!.Code);

        FleetCompositionBuilder draftClass = new();
        draftClass.ForFleet(fleetId, playerId).WithinBounds(bounds)
            .AddShip(shipId, draft, Vector2D.Create(20, 20).Value, heading);
        Assert.Equal("FleetComposition.UnpublishedShipClass", draftClass.Build().Error!.Code);

        // Uninitialized heading
        FleetCompositionBuilder badHeading = new();
        badHeading.ForFleet(fleetId, playerId).WithinBounds(bounds)
            .AddShip(shipId, published, Vector2D.Create(20, 20).Value, default);
        Assert.Equal("FleetComposition.InvalidHeading", badHeading.Build().Error!.Code);

        // Out of bounds (center at 3, 20 with radius 5 -> min x = -2 < 0)
        FleetCompositionBuilder outOfBounds = new();
        outOfBounds.ForFleet(fleetId, playerId).WithinBounds(bounds)
            .AddShip(shipId, published, Vector2D.Create(3, 20).Value, heading);
        Assert.Equal("FleetComposition.OutOfBounds", outOfBounds.Build().Error!.Code);

        // Overlapping hitboxes (distance = 9.0 < 5.0 + 5.0)
        FleetCompositionBuilder overlapping = new();
        overlapping.ForFleet(fleetId, playerId).WithinBounds(bounds)
            .AddShip(ShipId.New(), published, Vector2D.Create(20, 20).Value, heading)
            .AddShip(ShipId.New(), published, Vector2D.Create(29, 20).Value, heading);
        Assert.Equal("FleetComposition.OverlappingShips", overlapping.Build().Error!.Code);

        // Extreme-scale hitbox overlap must not suffer squared-distance overflow (2e154) or underflow (1e-170)
        SectorBounds hugeBounds = SectorBounds.Create(-1e160, 1e160, -1e160, 1e160).Value;
        ShipClass hugeClass = CreatePublishedShipClass(hitboxRadius: 2e154);
        FleetCompositionBuilder hugeOverlap = new();
        hugeOverlap.ForFleet(fleetId, playerId).WithinBounds(hugeBounds)
            .AddShip(ShipId.New(), hugeClass, Vector2D.Zero, heading)
            .AddShip(ShipId.New(), hugeClass, Vector2D.Create(1.5e154, 0.0).Value, heading);
        Assert.Equal("FleetComposition.OverlappingShips", hugeOverlap.Build().Error!.Code);

        SectorBounds tinyBounds = SectorBounds.Create(-1.0, 1.0, -1.0, 1.0).Value;
        ShipClass tinyClass = CreatePublishedShipClass(hitboxRadius: 1e-170);
        FleetCompositionBuilder tinyOverlap = new();
        tinyOverlap.ForFleet(fleetId, playerId).WithinBounds(tinyBounds)
            .AddShip(ShipId.New(), tinyClass, Vector2D.Zero, heading)
            .AddShip(ShipId.New(), tinyClass, Vector2D.Create(5e-171, 0.0).Value, heading);
        Assert.Equal("FleetComposition.OverlappingShips", tinyOverlap.Build().Error!.Code);
    }

    [Fact]
    public void FleetComposition_ValidateArenaReadiness_ShouldDetectCrossFleetViolationsAndAllowTouching()
    {
        SectorBounds boundsA = SectorBounds.CreateFromSize(100.0, 100.0).Value;
        SectorBounds boundsB = SectorBounds.CreateFromSize(200.0, 200.0).Value;
        ShipClass shipClass = CreatePublishedShipClass(hitboxRadius: 5.0);
        DiscreteAngle heading = DiscreteAngle.Create(0).Value;

        FleetId fleet1Id = FleetId.New();
        FleetId fleet2Id = FleetId.New();
        PlayerId player1Id = PlayerId.New();
        PlayerId player2Id = PlayerId.New();
        ShipId ship1Id = ShipId.New();
        ShipId ship2Id = ShipId.New();

        FleetComposition first = BuildSingle(fleet1Id, player1Id, boundsA, ship1Id, shipClass, Vector2D.Create(20, 20).Value, heading);
        FleetComposition touchingSecond = BuildSingle(fleet2Id, player2Id, boundsA, ship2Id, shipClass, Vector2D.Create(30, 20).Value, heading);

        Assert.Throws<ArgumentNullException>(() => FleetComposition.ValidateArenaReadiness(null!, touchingSecond));
        Assert.Throws<ArgumentNullException>(() => FleetComposition.ValidateArenaReadiness(first, null!));

        // Exact touching distance (10.0 == 5.0 + 5.0) across fleets is valid
        Assert.True(FleetComposition.ValidateArenaReadiness(first, touchingSecond).IsSuccess);

        FleetComposition diffBounds = BuildSingle(fleet2Id, player2Id, boundsB, ship2Id, shipClass, Vector2D.Create(80, 80).Value, heading);
        Assert.Equal("FleetComposition.MismatchedBounds", FleetComposition.ValidateArenaReadiness(first, diffBounds).Error!.Code);

        FleetComposition sameFleet = BuildSingle(fleet1Id, player2Id, boundsA, ship2Id, shipClass, Vector2D.Create(80, 80).Value, heading);
        Assert.Equal("FleetComposition.DuplicateFleetId", FleetComposition.ValidateArenaReadiness(first, sameFleet).Error!.Code);

        FleetComposition samePlayer = BuildSingle(fleet2Id, player1Id, boundsA, ship2Id, shipClass, Vector2D.Create(80, 80).Value, heading);
        Assert.Equal("FleetComposition.DuplicatePlayerId", FleetComposition.ValidateArenaReadiness(first, samePlayer).Error!.Code);

        FleetComposition sameShip = BuildSingle(fleet2Id, player2Id, boundsA, ship1Id, shipClass, Vector2D.Create(80, 80).Value, heading);
        Assert.Equal("FleetComposition.DuplicateShipIdAcrossFleets", FleetComposition.ValidateArenaReadiness(first, sameShip).Error!.Code);

        FleetComposition overlapping = BuildSingle(fleet2Id, player2Id, boundsA, ship2Id, shipClass, Vector2D.Create(25, 20).Value, heading);
        Assert.Equal("FleetComposition.OverlappingShipsAcrossFleets", FleetComposition.ValidateArenaReadiness(first, overlapping).Error!.Code);
    }

    [Fact]
    public void MacroFleetCompositionBuilder_ShouldForwardConfigurationToAllInnerBuildersWithoutBuildMethod()
    {
        SectorBounds bounds = SectorBounds.CreateFromSize(100.0, 100.0).Value;
        ShipClass shipClass = CreatePublishedShipClass(hitboxRadius: 4.0);
        FleetId fleetId = FleetId.New();
        PlayerId playerId = PlayerId.New();
        ShipId shipId = ShipId.New();
        Vector2D pos = Vector2D.Create(30.0, 40.0).Value;
        DiscreteAngle heading = DiscreteAngle.Create(2).Value;

        Assert.Throws<ArgumentNullException>(() => new MacroFleetCompositionBuilder(null!));
        Assert.Throws<ArgumentException>(() => new MacroFleetCompositionBuilder([]));
        Assert.Throws<ArgumentException>(() => new MacroFleetCompositionBuilder([new FleetCompositionBuilder(), null!]));

        FleetCompositionBuilder first = new();
        FleetCompositionBuilder second = new();
        MacroFleetCompositionBuilder macro = new([first, second]);
        Assert.Equal(2, macro.BuilderCount);

        IFleetCompositionBuilder chained = macro
            .ForFleet(fleetId, playerId)
            .WithinBounds(bounds)
            .AddShip(shipId, shipClass, pos, heading);
        Assert.Same(macro, chained);

        FleetComposition c1 = first.Build().Value;
        FleetComposition c2 = second.Build().Value;
        Assert.Equal(c1.FleetId, c2.FleetId);
        Assert.Equal(c1.PlayerId, c2.PlayerId);
        Assert.Equal(c1.Placements[0].ShipId, c2.Placements[0].ShipId);
    }

    private static FleetComposition BuildSingle(
        FleetId fleetId,
        PlayerId playerId,
        SectorBounds bounds,
        ShipId shipId,
        ShipClass shipClass,
        Vector2D position,
        DiscreteAngle heading)
    {
        FleetCompositionBuilder builder = new();
        _ = builder.ForFleet(fleetId, playerId).WithinBounds(bounds).AddShip(shipId, shipClass, position, heading);
        return builder.Build().Value;
    }
}
