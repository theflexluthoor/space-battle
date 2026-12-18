using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Serialization;

using SpaceBattle.BattleCore.Abstractions;
using SpaceBattle.BattleCore.Catalogs;
using SpaceBattle.BattleCore.Commands;
using SpaceBattle.BattleCore.Entities;
using SpaceBattle.BattleCore.Extensions;
using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.BattleCore.Session;
using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;
using SpaceBattle.Rules.Bus;
using SpaceBattle.Rules.Resources;

namespace SpaceBattle.Rules.Tests;

public sealed class ResourceInterceptorsTests
{
    private static readonly DateTimeOffset BaseTimestamp = new(2026, 12, 11, 10, 0, 0, TimeSpan.Zero);
    private static readonly SectorBounds Arena = SectorBounds.CreateFromSize(100.0, 100.0).Value;
    private static readonly WeaponTypeId TorpedoId = WeaponTypeId.Create("torpedo");

    [Fact]
    public void ShipFuelTank_ShouldEnforceNonNegativeBalanceAndCapacityBounds()
    {
        FixedTimeProvider clock = new(BaseTimestamp);
        ShipId shipId = ShipId.New();

        Assert.Throws<ArgumentNullException>(() => ShipFuelTank.Create(shipId, 10, 5, null!));
        Assert.Equal("FuelTank.EmptyShipId", ShipFuelTank.Create(default, 10, 5, clock).Error!.Code);
        Assert.Equal("FuelTank.NegativeCapacity", ShipFuelTank.Create(shipId, -1, 0, clock).Error!.Code);
        Assert.Equal("FuelTank.NegativeBalance", ShipFuelTank.Create(shipId, 10, -1, clock).Error!.Code);
        Assert.Equal("FuelTank.BalanceExceedsCapacity", ShipFuelTank.Create(shipId, 10, 11, clock).Error!.Code);

        ShipFuelTank tank = ShipFuelTank.CreateFull(shipId, 10, clock).Value;
        Assert.Equal(shipId, tank.ShipId);
        Assert.Equal(10, tank.Capacity);
        Assert.Equal(10, tank.Balance);
        Assert.Equal(0, tank.RemainingCapacity);
        Assert.True(tank.IsFull);
        Assert.False(tank.IsEmpty);

        Assert.False(tank.CanConsume(-1));
        Assert.False(tank.CanConsume(11));
        Assert.True(tank.CanConsume(0));
        Assert.True(tank.CanConsume(10));

        Assert.Equal("FuelTank.NegativeConsumption", tank.Consume(-2).Error!.Code);
        Assert.Equal("FuelTank.InsufficientFuel", tank.Consume(11).Error!.Code);
        Assert.Equal(10, tank.Balance);

        Assert.True(tank.Consume(4).IsSuccess);
        Assert.Equal(6, tank.Balance);
        Assert.Equal(4, tank.RemainingCapacity);
        Assert.False(tank.IsFull);
        Assert.False(tank.IsEmpty);

        FuelConsumedEvent consumed = Assert.IsType<FuelConsumedEvent>(Assert.Single(tank.DomainEvents));
        Assert.NotEqual(Guid.Empty, consumed.EventId);
        Assert.Equal(BaseTimestamp, consumed.OccurredAtUtc);
        Assert.Equal(shipId, consumed.ShipId);
        Assert.Equal(4, consumed.Amount);
        Assert.Equal(6, consumed.RemainingBalance);
        Assert.Equal(10, consumed.Capacity);

        Assert.Equal("FuelTank.InvalidRefillAmount", tank.Refill(0).Error!.Code);
        Assert.Equal("FuelTank.InvalidRefillAmount", tank.Refill(-3).Error!.Code);
        Assert.Equal("FuelTank.CapacityExceeded", tank.Refill(5).Error!.Code);
        Assert.Equal(6, tank.Balance);

        Assert.True(tank.Refill(4).IsSuccess);
        Assert.Equal(10, tank.Balance);
        Assert.True(tank.IsFull);

        FuelRefilledEvent refilled = Assert.IsType<FuelRefilledEvent>(tank.DomainEvents[1]);
        Assert.NotEqual(Guid.Empty, refilled.EventId);
        Assert.Equal(BaseTimestamp, refilled.OccurredAtUtc);
        Assert.Equal(shipId, refilled.ShipId);
        Assert.Equal(4, refilled.Amount);
        Assert.Equal(10, refilled.NewBalance);
        Assert.Equal(10, refilled.Capacity);

        Assert.True(tank.Consume(10).IsSuccess);
        Assert.True(tank.IsEmpty);
        Assert.Equal(0, tank.Balance);

        tank.ClearDomainEvents();
        Assert.Empty(tank.DomainEvents);
    }

    [Fact]
    public void ShipAmmoBay_ShouldEnforceNonNegativeCountAndCapacityBounds()
    {
        FixedTimeProvider clock = new(BaseTimestamp);
        ShipId shipId = ShipId.New();

        Assert.Throws<ArgumentNullException>(() => ShipAmmoBay.Create(shipId, 5, 2, null!));
        Assert.Equal("AmmoBay.EmptyShipId", ShipAmmoBay.Create(default, 5, 2, clock).Error!.Code);
        Assert.Equal("AmmoBay.NegativeCapacity", ShipAmmoBay.Create(shipId, -1, 0, clock).Error!.Code);
        Assert.Equal("AmmoBay.NegativeCount", ShipAmmoBay.Create(shipId, 5, -1, clock).Error!.Code);
        Assert.Equal("AmmoBay.CountExceedsCapacity", ShipAmmoBay.Create(shipId, 5, 6, clock).Error!.Code);

        ShipAmmoBay bay = ShipAmmoBay.CreateFull(shipId, 2, clock).Value;
        Assert.Equal(shipId, bay.ShipId);
        Assert.Equal(2, bay.Capacity);
        Assert.Equal(2, bay.Count);
        Assert.True(bay.HasAmmo());

        Assert.True(bay.ConsumeMissile().IsSuccess);
        Assert.Equal(1, bay.Count);
        Assert.True(bay.HasAmmo());

        AmmoConsumedEvent consumed = Assert.IsType<AmmoConsumedEvent>(Assert.Single(bay.DomainEvents));
        Assert.NotEqual(Guid.Empty, consumed.EventId);
        Assert.Equal(BaseTimestamp, consumed.OccurredAtUtc);
        Assert.Equal(shipId, consumed.ShipId);
        Assert.Equal(1, consumed.ConsumedCount);
        Assert.Equal(1, consumed.RemainingCount);
        Assert.Equal(2, consumed.Capacity);

        Assert.True(bay.ConsumeMissile().IsSuccess);
        Assert.Equal(0, bay.Count);
        Assert.False(bay.HasAmmo());

        Assert.Equal("AmmoBay.Empty", bay.ConsumeMissile().Error!.Code);
        Assert.Equal(0, bay.Count);

        bay.ClearDomainEvents();
        Assert.Empty(bay.DomainEvents);
    }

    [Fact]
    public void ShipFuelAndAmmoRegistries_ShouldRegisterValidateAndOrderCanonically()
    {
        FixedTimeProvider clock = new(BaseTimestamp);
        ShipClass corvette = CreateShipClass(fuelCapacity: 25, ammoCapacity: 4);
        ShipId lowId = ShipId.Parse("11111111-0000-0000-0000-000000000001");
        ShipId highId = ShipId.Parse("11111111-0000-0000-0000-000000000002");

        FleetComposition compA = BuildSingleShipComposition(
            FleetId.New(), PlayerId.New(), highId, corvette, Vector2D.Create(20, 50).Value, DiscreteAngle.Create(0).Value);
        FleetComposition compB = BuildSingleShipComposition(
            FleetId.New(), PlayerId.New(), lowId, corvette, Vector2D.Create(80, 50).Value, DiscreteAngle.Create(4).Value);

        // Fuel registry validation
        Assert.Throws<ArgumentNullException>(() => ShipFuelRegistry.CreateForCompositions(null!, clock));
        Assert.Throws<ArgumentNullException>(() => ShipFuelRegistry.CreateForCompositions([compA], null!));
        Assert.Equal("FuelRegistry.NullComposition", ShipFuelRegistry.CreateForCompositions([compA, null!], clock).Error!.Code);
        Assert.Equal("FuelRegistry.DuplicateShipId", ShipFuelRegistry.CreateForCompositions([compA, compA], clock).Error!.Code);

        ShipFuelRegistry fuelRegistry = ShipFuelRegistry.CreateForCompositions([compA, compB], clock).Value;
        Assert.Throws<ArgumentNullException>(() => fuelRegistry.Register(null!));
        Assert.Equal([lowId, highId], fuelRegistry.GetAll().Select(static t => t.ShipId).ToArray());
        Assert.True(fuelRegistry.TryGet(lowId, out ShipFuelTank? lowTank));
        Assert.Equal(25, lowTank.Balance);
        Assert.False(fuelRegistry.TryGet(ShipId.New(), out _));

        // Ammo registry validation
        Assert.Throws<ArgumentNullException>(() => ShipAmmoRegistry.CreateForCompositions(null!, clock));
        Assert.Throws<ArgumentNullException>(() => ShipAmmoRegistry.CreateForCompositions([compA], null!));
        Assert.Equal("AmmoRegistry.NullComposition", ShipAmmoRegistry.CreateForCompositions([compA, null!], clock).Error!.Code);
        Assert.Equal("AmmoRegistry.DuplicateShipId", ShipAmmoRegistry.CreateForCompositions([compA, compA], clock).Error!.Code);

        ShipAmmoRegistry ammoRegistry = ShipAmmoRegistry.CreateForCompositions([compA, compB], clock).Value;
        Assert.Throws<ArgumentNullException>(() => ammoRegistry.Register(null!));
        Assert.Equal([lowId, highId], ammoRegistry.GetAll().Select(static b => b.ShipId).ToArray());
        Assert.True(ammoRegistry.TryGet(highId, out ShipAmmoBay? highBay));
        Assert.Equal(4, highBay.Count);
        Assert.False(ammoRegistry.TryGet(ShipId.New(), out _));
    }

    [Fact]
    public void FuelConfigPoliciesAndInterceptors_ShouldValidateGuardsAndPolymorphicDispatch()
    {
        FixedTimeProvider clock = new(BaseTimestamp);

        Assert.True(FuelConsumptionConfig.Standard.IsInitialized);
        Assert.Equal(2, FuelConsumptionConfig.Standard.MoveCost);
        Assert.Equal(1, FuelConsumptionConfig.Standard.RotateCostPerStep);
        Assert.False(default(FuelConsumptionConfig).IsInitialized);

        Assert.Equal("FuelConfig.NegativeMoveCost", FuelConsumptionConfig.Create(-1, 1).Error!.Code);
        Assert.Equal("FuelConfig.NegativeRotateCost", FuelConsumptionConfig.Create(1, -1).Error!.Code);

        FuelConsumptionConfig customConfig = FuelConsumptionConfig.Create(3, 2).Value;
        Assert.Equal(3, customConfig.MoveCost);
        Assert.Equal(2, customConfig.RotateCostPerStep);

        Assert.Throws<ArgumentOutOfRangeException>(() => new MoveFuelActionPolicy(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RotateFuelActionPolicy(-1));

        MoveFuelActionPolicy movePolicy = new(3);
        RotateFuelActionPolicy rotatePolicy = new(2);
        Assert.Throws<ArgumentNullException>(() => movePolicy.CalculateRequiredFuel(null!));
        Assert.Throws<ArgumentNullException>(() => movePolicy.CreateInsufficientFuelError(null!, 3, 0));
        Assert.Throws<ArgumentNullException>(() => movePolicy.CreateBlockedEvent(null!, 3, 0));
        Assert.Throws<ArgumentNullException>(() => rotatePolicy.CalculateRequiredFuel(null!));
        Assert.Throws<ArgumentNullException>(() => rotatePolicy.CreateInsufficientFuelError(null!, 2, 0));
        Assert.Throws<ArgumentNullException>(() => rotatePolicy.CreateBlockedEvent(null!, 2, 0));

        ShipFuelRegistry fuelRegistry = new();
        ShipId shipId = ShipId.New();
        _ = fuelRegistry.Register(ShipFuelTank.Create(shipId, capacity: 10, initialBalance: 1, clock).Value);

        // FuelConsumptionInterceptor constructor guards
        Assert.Throws<ArgumentNullException>(() => new FuelConsumptionInterceptor(null!, [movePolicy]));
        Assert.Throws<ArgumentNullException>(() => new FuelConsumptionInterceptor(fuelRegistry, null!));
        Assert.Throws<ArgumentException>(() => new FuelConsumptionInterceptor(fuelRegistry, [movePolicy], default(RuleId)));
        Assert.Throws<ArgumentNullException>(() => new FuelConsumptionInterceptor(fuelRegistry, [movePolicy, null!]));
        Assert.Throws<ArgumentException>(() => new FuelConsumptionInterceptor(fuelRegistry, [movePolicy, new MoveFuelActionPolicy(5)]));

        // FuelRulePlugin.Create guards and metadata
        Assert.Throws<ArgumentNullException>(() => FuelRulePlugin.Create(null!, customConfig));
        Assert.Equal("FuelRulePlugin.UninitializedConfig", FuelRulePlugin.Create(fuelRegistry, default).Error!.Code);
        Assert.Equal("FuelRulePlugin.EmptyRuleId", FuelRulePlugin.Create(fuelRegistry, customConfig, default(RuleId)).Error!.Code);

        FuelRulePlugin defaultFuelPlugin = FuelRulePlugin.Create(fuelRegistry, FuelConsumptionConfig.Standard).Value;
        Assert.Equal(FuelRulePlugin.DefaultRuleId, defaultFuelPlugin.Id);
        Assert.Equal(FuelRulePlugin.DefaultPriority, defaultFuelPlugin.Priority);
        Assert.Same(fuelRegistry, defaultFuelPlugin.Registry);
        Assert.Equal(FuelConsumptionConfig.Standard, defaultFuelPlugin.Configuration);
        Assert.Same(defaultFuelPlugin.Interceptor, defaultFuelPlugin.ActionInterceptor);
        Assert.Null(defaultFuelPlugin.TickPhaseHook);

        RuleId customFuelRuleId = RuleId.Create("rules.custom-fuel");
        FuelRulePlugin customFuelPlugin = FuelRulePlugin.Create(fuelRegistry, customConfig, customFuelRuleId, priority: 5).Value;
        Assert.Equal(customFuelRuleId, customFuelPlugin.Id);
        Assert.Equal(5, customFuelPlugin.Priority);

        FuelConsumptionInterceptor fuelInterceptor = customFuelPlugin.Interceptor;
        Assert.Throws<ArgumentNullException>(() => fuelInterceptor.BeforeAction(null!));
        Assert.Throws<ArgumentNullException>(() => fuelInterceptor.AfterActionCommitted(null!));

        // Unrelated action passes through and does nothing on commit
        List<IDomainEvent> events = [];
        BattleActionContext launchCtx = CreateActionContext(shipId, LaunchMissileCommand.CanonicalType, events);
        Assert.True(fuelInterceptor.BeforeAction(launchCtx).IsAllowed);
        fuelInterceptor.AfterActionCommitted(launchCtx);
        Assert.Empty(events);

        // Unregistered ship is blocked on BeforeAction and ignored on AfterActionCommitted
        BattleActionContext unknownShipCtx = CreateActionContext(ShipId.New(), MoveShipCommand.CanonicalType, events);
        ActionInterceptionDecision unknownDecision = fuelInterceptor.BeforeAction(unknownShipCtx);
        Assert.True(unknownDecision.IsBlocked);
        Assert.Equal("Fuel.TankNotRegistered", unknownDecision.Reason!.Code);
        Assert.Equal(customFuelRuleId, unknownDecision.BlockedByRuleId);
        fuelInterceptor.AfterActionCommitted(unknownShipCtx);

        // Rotate with steps = 0 clamps to 1 step via Math.Max(1, steps) -> requires 2 > balance 1 -> blocked
        BattleActionContext rotateZeroStepsCtx = CreateActionContext(
            shipId, RotateShipCommand.CanonicalType, events, rotationDirection: RotationDirection.Clockwise, rotationSteps: 0);
        ActionInterceptionDecision rotateDecision = fuelInterceptor.BeforeAction(rotateZeroStepsCtx);
        Assert.True(rotateDecision.IsBlocked);
        Assert.Equal("Fuel.InsufficientForRotate", rotateDecision.Reason!.Code);
        RotateBlockedByFuelEvent rotateBlocked = Assert.IsType<RotateBlockedByFuelEvent>(Assert.Single(events));
        Assert.NotEqual(Guid.Empty, rotateBlocked.EventId);
        Assert.Equal(BaseTimestamp, rotateBlocked.OccurredAtUtc);
        Assert.Equal(rotateZeroStepsCtx.SessionId, rotateBlocked.SessionId);
        Assert.Equal(1, rotateBlocked.TickNumber);
        Assert.Equal(rotateZeroStepsCtx.FleetId, rotateBlocked.FleetId);
        Assert.Equal(shipId, rotateBlocked.ShipId);
        Assert.Equal(1, rotateBlocked.RotationSteps);
        Assert.Equal(2, rotateBlocked.RequiredFuel);
        Assert.Equal(1, rotateBlocked.AvailableFuel);
    }

    [Fact]
    public void AmmoInterceptorAndPlugin_ShouldValidateGuardsAndHandleUnrelatedAndUnregisteredShips()
    {
        FixedTimeProvider clock = new(BaseTimestamp);
        ShipAmmoRegistry ammoRegistry = new();
        ShipId emptyShip = ShipId.New();
        _ = ammoRegistry.Register(ShipAmmoBay.Create(emptyShip, capacity: 3, initialCount: 0, clock).Value);

        Assert.Throws<ArgumentNullException>(() => new AmmoConsumptionInterceptor(null!));
        Assert.Throws<ArgumentException>(() => new AmmoConsumptionInterceptor(ammoRegistry, default(RuleId)));

        AmmoConsumptionInterceptor standaloneAmmoInterceptor = new(ammoRegistry);
        Assert.Null(standaloneAmmoInterceptor.BeforeAction(
            CreateActionContext(emptyShip, LaunchMissileCommand.CanonicalType, [], weaponTypeId: TorpedoId)).BlockedByRuleId);

        Assert.Throws<ArgumentNullException>(() => AmmoRulePlugin.Create(null!));
        Assert.Equal("AmmoRulePlugin.EmptyRuleId", AmmoRulePlugin.Create(ammoRegistry, default(RuleId)).Error!.Code);

        AmmoRulePlugin defaultAmmoPlugin = AmmoRulePlugin.Create(ammoRegistry).Value;
        Assert.Equal(AmmoRulePlugin.DefaultRuleId, defaultAmmoPlugin.Id);
        Assert.Equal(AmmoRulePlugin.DefaultPriority, defaultAmmoPlugin.Priority);
        Assert.Same(ammoRegistry, defaultAmmoPlugin.Registry);
        Assert.Same(defaultAmmoPlugin.Interceptor, defaultAmmoPlugin.ActionInterceptor);
        Assert.Null(defaultAmmoPlugin.TickPhaseHook);

        RuleId customAmmoRuleId = RuleId.Create("rules.custom-ammo");
        AmmoRulePlugin customAmmoPlugin = AmmoRulePlugin.Create(ammoRegistry, customAmmoRuleId, priority: 15).Value;
        Assert.Equal(customAmmoRuleId, customAmmoPlugin.Id);
        Assert.Equal(15, customAmmoPlugin.Priority);

        AmmoConsumptionInterceptor interceptor = customAmmoPlugin.Interceptor;
        Assert.Throws<ArgumentNullException>(() => interceptor.BeforeAction(null!));
        Assert.Throws<ArgumentNullException>(() => interceptor.AfterActionCommitted(null!));

        // Unrelated Move action allowed & ignored
        List<IDomainEvent> events = [];
        BattleActionContext moveCtx = CreateActionContext(emptyShip, MoveShipCommand.CanonicalType, events);
        Assert.True(interceptor.BeforeAction(moveCtx).IsAllowed);
        interceptor.AfterActionCommitted(moveCtx);
        Assert.Empty(events);

        // Unregistered ship blocked on BeforeAction and ignored on AfterActionCommitted
        BattleActionContext unknownShipCtx = CreateActionContext(ShipId.New(), LaunchMissileCommand.CanonicalType, events, weaponTypeId: TorpedoId);
        ActionInterceptionDecision unknownDecision = interceptor.BeforeAction(unknownShipCtx);
        Assert.True(unknownDecision.IsBlocked);
        Assert.Equal("Ammo.BayNotRegistered", unknownDecision.Reason!.Code);
        Assert.Equal(customAmmoRuleId, unknownDecision.BlockedByRuleId);
        interceptor.AfterActionCommitted(unknownShipCtx);

        // Empty ammo blocks and emits MissileLaunchBlockedByEmptyAmmoEvent
        BattleActionContext emptyLaunchCtx = CreateActionContext(emptyShip, LaunchMissileCommand.CanonicalType, events, weaponTypeId: TorpedoId);
        ActionInterceptionDecision emptyDecision = interceptor.BeforeAction(emptyLaunchCtx);
        Assert.True(emptyDecision.IsBlocked);
        Assert.Equal("Ammo.Empty", emptyDecision.Reason!.Code);
        MissileLaunchBlockedByEmptyAmmoEvent blockedEvent = Assert.IsType<MissileLaunchBlockedByEmptyAmmoEvent>(Assert.Single(events));
        Assert.NotEqual(Guid.Empty, blockedEvent.EventId);
        Assert.Equal(BaseTimestamp, blockedEvent.OccurredAtUtc);
        Assert.Equal(emptyLaunchCtx.SessionId, blockedEvent.SessionId);
        Assert.Equal(1, blockedEvent.TickNumber);
        Assert.Equal(emptyLaunchCtx.FleetId, blockedEvent.FleetId);
        Assert.Equal(emptyShip, blockedEvent.ShipId);
        Assert.Equal(TorpedoId, blockedEvent.WeaponTypeId);
    }

    [Fact]
    public void ShipResourcesSummary_Capture_ShouldCombineFuelAndAmmoCanonically()
    {
        FixedTimeProvider clock = new(BaseTimestamp);
        ShipId shipA = ShipId.Parse("11111111-0000-0000-0000-000000000001");
        ShipId shipB = ShipId.Parse("11111111-0000-0000-0000-000000000002");
        ShipId shipC = ShipId.Parse("11111111-0000-0000-0000-000000000003");

        ShipResourcesSummary emptySummary = ShipResourcesSummary.Capture();
        Assert.Empty(emptySummary.Ships);
        Assert.Equal(0, emptySummary.TotalFuelBalance);
        Assert.Equal(0, emptySummary.TotalAmmoCount);
        Assert.False(emptySummary.TryGetShip(shipA, out _));

        ShipFuelRegistry fuelRegistry = new();
        _ = fuelRegistry.Register(ShipFuelTank.Create(shipB, 20, 12, clock).Value);
        _ = fuelRegistry.Register(ShipFuelTank.Create(shipA, 10, 7, clock).Value);

        ShipAmmoRegistry ammoRegistry = new();
        _ = ammoRegistry.Register(ShipAmmoBay.Create(shipC, 6, 4, clock).Value);
        _ = ammoRegistry.Register(ShipAmmoBay.Create(shipA, 5, 3, clock).Value);

        ShipResourcesSummary fuelOnly = ShipResourcesSummary.Capture(fuelRegistry: fuelRegistry);
        Assert.Equal(2, fuelOnly.Ships.Count);
        Assert.Equal(19, fuelOnly.TotalFuelBalance);
        Assert.Equal(0, fuelOnly.TotalAmmoCount);

        ShipResourcesSummary ammoOnly = ShipResourcesSummary.Capture(ammoRegistry: ammoRegistry);
        Assert.Equal(2, ammoOnly.Ships.Count);
        Assert.Equal(0, ammoOnly.TotalFuelBalance);
        Assert.Equal(7, ammoOnly.TotalAmmoCount);

        ShipResourcesSummary combined = ShipResourcesSummary.Capture(fuelRegistry, ammoRegistry);
        Assert.Equal([shipA, shipB, shipC], combined.Ships.Select(static s => s.ShipId).ToArray());
        Assert.Equal(19, combined.TotalFuelBalance);
        Assert.Equal(7, combined.TotalAmmoCount);

        Assert.True(combined.TryGetShip(shipA, out ShipResourceEntry? entryA));
        Assert.Equal(7, entryA.FuelBalance);
        Assert.Equal(10, entryA.FuelCapacity);
        Assert.Equal(3, entryA.AmmoCount);
        Assert.Equal(5, entryA.AmmoCapacity);

        Assert.True(combined.TryGetShip(shipB, out ShipResourceEntry? entryB));
        Assert.Equal(12, entryB.FuelBalance);
        Assert.Equal(20, entryB.FuelCapacity);
        Assert.Null(entryB.AmmoCount);
        Assert.Null(entryB.AmmoCapacity);

        Assert.True(combined.TryGetShip(shipC, out ShipResourceEntry? entryC));
        Assert.Null(entryC.FuelBalance);
        Assert.Null(entryC.FuelCapacity);
        Assert.Equal(4, entryC.AmmoCount);
        Assert.Equal(6, entryC.AmmoCapacity);
    }

    [Fact]
    public void BattleSession_WithFuelAndAmmoPluginsVsStandaloneCore_ShouldBlockBeforeMutationAndProveOCP()
    {
        FixedTimeProvider clock = new(BaseTimestamp);
        WeaponCatalog weapons = CreateWeaponCatalog(clock);
        ShipClass corvette = CreateShipClass(fuelCapacity: 3, ammoCapacity: 1, speed: 10.0);
        ShipClass edgeShipClass = CreateShipClass(fuelCapacity: 10, ammoCapacity: 0, speed: 10.0);

        FleetId fleetAId = FleetId.Parse("11111111-0000-0000-0000-000000000001");
        FleetId fleetBId = FleetId.Parse("11111111-0000-0000-0000-000000000002");
        PlayerId playerA = PlayerId.Parse("22222222-0000-0000-0000-000000000001");
        PlayerId playerB = PlayerId.Parse("22222222-0000-0000-0000-000000000002");
        ShipId shipA = ShipId.Parse("33333333-0000-0000-0000-000000000001");
        ShipId shipEdge = ShipId.Parse("33333333-0000-0000-0000-000000000002");
        ShipId shipB = ShipId.Parse("33333333-0000-0000-0000-000000000003");

        FleetCompositionBuilder builderA = new();
        _ = builderA
            .ForFleet(fleetAId, playerA)
            .WithinBounds(Arena)
            .AddShip(shipA, corvette, Vector2D.Create(20.0, 50.0).Value, DiscreteAngle.Create(0, 8).Value)
            .AddShip(shipEdge, edgeShipClass, Vector2D.Create(96.0, 20.0).Value, DiscreteAngle.Create(0, 8).Value);
        FleetComposition compA = builderA.Build().Value;

        FleetComposition compB = BuildSingleShipComposition(
            fleetBId, playerB, shipB, corvette, Vector2D.Create(80.0, 80.0).Value, DiscreteAngle.Create(4, 8).Value);

        DelegateBot botA = new(ctx => ctx.TickNumber switch
        {
            // Tick 1: shipA moves (fuel 3 -> 1), shipEdge tries OOB move (rejected by core -> fuel stays 10!)
            1 =>
            [
                MoveShipCommand.Create(shipA).Value,
                MoveShipCommand.Create(shipEdge).Value,
            ],
            // Tick 2: shipA tries to move (needs 2, has 1 -> BLOCKED, stays at x=30!)
            2 => [MoveShipCommand.Create(shipA).Value],
            // Tick 3: shipA tries 2-step rotate (needs 2, has 1 -> BLOCKED, heading unchanged!)
            3 => [RotateShipCommand.Create(shipA, RotationDirection.CounterClockwise, 2).Value],
            // Tick 4: shipA does 1-step rotate (fuel 1 -> 0) and launches missile (ammo 1 -> 0)
            4 =>
            [
                RotateShipCommand.Create(shipA, RotationDirection.CounterClockwise, 1).Value,
                LaunchMissileCommand.Create(shipA, TorpedoId).Value,
            ],
            // Tick 5: shipA tries to move (fuel 0 -> BLOCKED) and launch again (ammo 0 -> BLOCKED)
            5 =>
            [
                MoveShipCommand.Create(shipA).Value,
                LaunchMissileCommand.Create(shipA, TorpedoId).Value,
            ],
            _ => [],
        });

        DelegateBot idleBot = new(_ => []);

        // === Run 1: BattleSession WITH FuelRulePlugin + AmmoRulePlugin attached via RuleBus ===
        ShipFuelRegistry fuelRegistry = ShipFuelRegistry.CreateForCompositions([compA, compB], clock).Value;
        ShipAmmoRegistry ammoRegistry = ShipAmmoRegistry.CreateForCompositions([compA, compB], clock).Value;

        FuelRulePlugin fuelPlugin = FuelRulePlugin.Create(fuelRegistry, FuelConsumptionConfig.Standard).Value;
        AmmoRulePlugin ammoPlugin = AmmoRulePlugin.Create(ammoRegistry).Value;

        RuleBusBuilder busBuilder = new(clock);
        _ = busBuilder.AddPlugin(ammoPlugin).AddPlugin(fuelPlugin);
        RuleBus ruleBus = busBuilder.Build().Value;

        BattleSessionConfig config = BattleSessionConfig.Create(
            SessionId.New(), SeasonId.Create("2026-S1"), Arena, maxTicks: 10, seed: 42).Value;

        BattleSession restrictedSession = BattleSession.Create(
            config,
            new BattleFleetParticipant(compA, botA),
            new BattleFleetParticipant(compB, idleBot),
            weapons,
            clock,
            new BattleSessionPolicies { RulePipeline = ruleBus });

        // Tick 1: move succeeds (x: 20 -> 30, fuel: 3 -> 1); shipEdge OOB rejected -> fuel stays 10
        TickExecutionReport tick1 = restrictedSession.StepTick().Value;
        Assert.Equal(Vector2D.Create(30.0, 50.0).Value, tick1.RadarSnapshot.Fleets[0].Ships[0].Position);
        Assert.Contains(tick1.TickEvents, static e => e is FuelConsumedEvent);
        Assert.True(fuelRegistry.TryGet(shipA, out ShipFuelTank? tankA));
        Assert.Equal(1, tankA.Balance);
        Assert.True(fuelRegistry.TryGet(shipEdge, out ShipFuelTank? tankEdge));
        Assert.Equal(10, tankEdge.Balance);

        // Tick 2: Move blocked before coordinate mutation!
        TickExecutionReport tick2 = restrictedSession.StepTick().Value;
        Assert.Equal(Vector2D.Create(30.0, 50.0).Value, tick2.RadarSnapshot.Fleets[0].Ships[0].Position);
        MoveBlockedByFuelEvent moveBlocked = Assert.Single(tick2.TickEvents.OfType<MoveBlockedByFuelEvent>());
        Assert.NotEqual(Guid.Empty, moveBlocked.EventId);
        Assert.Equal(BaseTimestamp, moveBlocked.OccurredAtUtc);
        Assert.Equal(config.SessionId, moveBlocked.SessionId);
        Assert.Equal(2, moveBlocked.TickNumber);
        Assert.Equal(fleetAId, moveBlocked.FleetId);
        Assert.Equal(shipA, moveBlocked.ShipId);
        Assert.Equal(2, moveBlocked.RequiredFuel);
        Assert.Equal(1, moveBlocked.AvailableFuel);
        Assert.Equal(1, tankA.Balance);

        // Tick 3: 2-step rotate blocked before heading mutation!
        TickExecutionReport tick3 = restrictedSession.StepTick().Value;
        Assert.Equal(0, tick3.RadarSnapshot.Fleets[0].Ships[0].Heading.Direction);
        Assert.Single(tick3.TickEvents.OfType<RotateBlockedByFuelEvent>());
        Assert.Equal(1, tankA.Balance);

        // Tick 4: 1-step rotate succeeds (fuel 1 -> 0) and launch succeeds (ammo 1 -> 0)
        TickExecutionReport tick4 = restrictedSession.StepTick().Value;
        Assert.Equal(1, tick4.RadarSnapshot.Fleets[0].Ships[0].Heading.Direction);
        Assert.Equal(0, tankA.Balance);
        Assert.Contains(tick4.TickEvents, static e => e is AmmoConsumedEvent);
        Assert.Single(tick4.TickEvents.OfType<MissileLaunchedEvent>());

        // Tick 5: Both Move (fuel 0) and Launch (ammo 0) blocked -> ship stays at x=30 and fires no missile
        TickExecutionReport tick5 = restrictedSession.StepTick().Value;
        Assert.Equal(Vector2D.Create(30.0, 50.0).Value, tick5.RadarSnapshot.Fleets[0].Ships[0].Position);
        Assert.Single(tick5.TickEvents.OfType<MoveBlockedByFuelEvent>());
        Assert.Single(tick5.TickEvents.OfType<MissileLaunchBlockedByEmptyAmmoEvent>());
        Assert.DoesNotContain(tick5.TickEvents, static e => e is MissileLaunchedEvent);

        ShipResourcesSummary finalSummary = ShipResourcesSummary.Capture(fuelRegistry, ammoRegistry);
        Assert.True(finalSummary.TryGetShip(shipA, out ShipResourceEntry? shipAResources));
        Assert.Equal(0, shipAResources.FuelBalance);
        Assert.Equal(0, shipAResources.AmmoCount);

        // === Run 2 (OCP Demonstration): Identical BattleCore session WITHOUT Fuel/Ammo plugins ===
        BattleSession unrestrictedSession = BattleSession.Create(
            config,
            new BattleFleetParticipant(compA, botA),
            new BattleFleetParticipant(compB, idleBot),
            weapons,
            clock);

        _ = unrestrictedSession.StepTick().Value; // Tick 1: x=30
        TickExecutionReport coreTick2 = unrestrictedSession.StepTick().Value; // Tick 2: x=40 (unblocked!)
        TickExecutionReport coreTick3 = unrestrictedSession.StepTick().Value; // Tick 3: heading=2 (unblocked!)
        _ = unrestrictedSession.StepTick().Value; // Tick 4: heading=3, launches missile 1
        TickExecutionReport coreTick5 = unrestrictedSession.StepTick().Value; // Tick 5: moves & launches missile 2!

        Assert.Equal(Vector2D.Create(40.0, 50.0).Value, coreTick2.RadarSnapshot.Fleets[0].Ships[0].Position);
        Assert.Equal(2, coreTick3.RadarSnapshot.Fleets[0].Ships[0].Heading.Direction);
        Assert.Single(coreTick5.TickEvents.OfType<MissileLaunchedEvent>());
        Assert.DoesNotContain(coreTick5.TickEvents, static e => e is BattleCommandBlockedEvent);
    }

    [Fact]
    public void Resources_OverflowGuardsJsonRoundTripEventValidationAndEncapsulation_ShouldHold()
    {
        JsonSerializerOptions options = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault };
        FixedTimeProvider clock = new(BaseTimestamp);
        DateTimeOffset nonUtc = new(2026, 12, 11, 13, 0, 0, TimeSpan.FromHours(3));
        Guid eventId = Guid.NewGuid();
        SessionId sessionId = SessionId.New();
        FleetId fleetId = FleetId.New();
        ShipId shipA = ShipId.Parse("11111111-0000-0000-0000-000000000001");
        ShipId shipB = ShipId.Parse("11111111-0000-0000-0000-000000000002");

        // 1. RotateFuelActionPolicy 32-bit overflow regression (4 * 1_073_741_824 = 4_294_967_296L must NOT wrap to 0)
        ShipFuelRegistry overflowFuelRegistry = new();
        ShipFuelTank emptyTank = ShipFuelTank.Create(shipA, capacity: 10, initialBalance: 0, clock).Value;
        _ = overflowFuelRegistry.Register(emptyTank);
        Assert.IsType<ReadOnlyCollection<ShipFuelTank>>(overflowFuelRegistry.GetAll());
        Assert.IsType<ReadOnlyCollection<IDomainEvent>>(emptyTank.DomainEvents);

        FuelConsumptionInterceptor overflowInterceptor = new(
            overflowFuelRegistry,
            [new RotateFuelActionPolicy(costPerStep: 4)],
            RuleId.Create("rules.fuel"));
        List<IDomainEvent> overflowEvents = [];
        BattleActionContext hugeRotateCtx = CreateActionContext(
            shipA,
            RotateShipCommand.CanonicalType,
            overflowEvents,
            RotationDirection.Clockwise,
            rotationSteps: 1_073_741_824);

        ActionInterceptionDecision overflowDecision = overflowInterceptor.BeforeAction(hugeRotateCtx);
        Assert.True(overflowDecision.IsBlocked);
        RotateBlockedByFuelEvent rotateOverflowEvt = Assert.IsType<RotateBlockedByFuelEvent>(Assert.Single(overflowEvents));
        Assert.Equal(4_294_967_296L, rotateOverflowEvt.RequiredFuel);
        Assert.Equal(0, rotateOverflowEvt.AvailableFuel);

        // 2. FuelConsumptionConfig JSON round-trip (including 0 costs with WhenWritingDefault)
        FuelConsumptionConfig zeroCost = FuelConsumptionConfig.Create(0, 0).Value;
        Assert.Equal(zeroCost, JsonSerializer.Deserialize<FuelConsumptionConfig>(
            JsonSerializer.Serialize(zeroCost, options), options));
        Assert.Throws<JsonException>(() => JsonSerializer.Serialize(default(FuelConsumptionConfig), options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<FuelConsumptionConfig>(
            "{\"MoveCost\":-1,\"RotateCostPerStep\":0}", options));

        // 3. ShipResourcesSummary long totals (int.MaxValue + int.MaxValue must NOT overflow) + JSON round-trip + ReadOnlyCollection
        ShipFuelRegistry largeFuelRegistry = new();
        _ = largeFuelRegistry.Register(ShipFuelTank.CreateFull(shipA, int.MaxValue, clock).Value);
        _ = largeFuelRegistry.Register(ShipFuelTank.CreateFull(shipB, int.MaxValue, clock).Value);

        ShipAmmoRegistry largeAmmoRegistry = new();
        ShipAmmoBay bayA = ShipAmmoBay.CreateFull(shipA, int.MaxValue, clock).Value;
        _ = largeAmmoRegistry.Register(bayA);
        _ = largeAmmoRegistry.Register(ShipAmmoBay.CreateFull(shipB, int.MaxValue, clock).Value);
        Assert.IsType<ReadOnlyCollection<ShipAmmoBay>>(largeAmmoRegistry.GetAll());
        Assert.IsType<ReadOnlyCollection<IDomainEvent>>(bayA.DomainEvents);

        ShipResourcesSummary largeSummary = ShipResourcesSummary.Capture(largeFuelRegistry, largeAmmoRegistry);
        Assert.IsType<ReadOnlyCollection<ShipResourceEntry>>(largeSummary.Ships);
        Assert.Equal(2L * int.MaxValue, largeSummary.TotalFuelBalance);
        Assert.Equal(2L * int.MaxValue, largeSummary.TotalAmmoCount);

        ShipResourcesSummary roundTrippedSummary = JsonSerializer.Deserialize<ShipResourcesSummary>(
            JsonSerializer.Serialize(largeSummary, options), options)!;
        Assert.Equal(largeSummary.TotalFuelBalance, roundTrippedSummary.TotalFuelBalance);
        Assert.Equal(largeSummary.TotalAmmoCount, roundTrippedSummary.TotalAmmoCount);
        Assert.Equal(largeSummary.Ships, roundTrippedSummary.Ships);

        // Unsorted JSON payload with partial entries (fuel-only / ammo-only) sorts canonically and computes totals
        ShipResourceEntry fuelOnlyEntry = new(shipB, 5, 10, null, null);
        ShipResourceEntry ammoOnlyEntry = new(shipA, null, null, 3, 6);
        string unsortedSummaryJson = $"{{\"Ships\":[{JsonSerializer.Serialize(fuelOnlyEntry)},{JsonSerializer.Serialize(ammoOnlyEntry)}]}}";
        ShipResourcesSummary sortedSummary = JsonSerializer.Deserialize<ShipResourcesSummary>(unsortedSummaryJson, options)!;
        Assert.Equal([shipA, shipB], sortedSummary.Ships.Select(static s => s.ShipId).ToArray());
        Assert.Equal(5L, sortedSummary.TotalFuelBalance);
        Assert.Equal(3L, sortedSummary.TotalAmmoCount);

        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ShipResourcesSummary>("{\"Ships\":null}", options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ShipResourcesSummary>("{\"Ships\":[null]}", options));
        string dupSummaryJson = $"{{\"Ships\":[{JsonSerializer.Serialize(fuelOnlyEntry)},{JsonSerializer.Serialize(fuelOnlyEntry)}]}}";
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ShipResourcesSummary>(dupSummaryJson, options));

        // ShipResourceEntry invariant validation
        Assert.Throws<ArgumentException>(() => new ShipResourceEntry(default, null, null, null, null));
        Assert.Throws<ArgumentException>(() => new ShipResourceEntry(shipA, 5, null, null, null));
        Assert.Throws<ArgumentException>(() => new ShipResourceEntry(shipA, null, 10, null, null));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ShipResourceEntry(shipA, 0, -1, null, null));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ShipResourceEntry(shipA, -1, 10, null, null));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ShipResourceEntry(shipA, 11, 10, null, null));
        Assert.Throws<ArgumentException>(() => new ShipResourceEntry(shipA, null, null, 1, null));

        // 4. All 6 ResourceEvents: UTC normalization, JSON round-trip with WhenWritingDefault, and invariant validation
        FuelConsumedEvent fuelConsumed = new(eventId, nonUtc, shipA, 0, 0, 0);
        Assert.Equal(TimeSpan.Zero, fuelConsumed.OccurredAtUtc.Offset);
        Assert.Equal(fuelConsumed, JsonSerializer.Deserialize<FuelConsumedEvent>(JsonSerializer.Serialize(fuelConsumed, options), options));
        Assert.Throws<ArgumentException>(() => new FuelConsumedEvent(Guid.Empty, nonUtc, shipA, 1, 0, 1));
        Assert.Throws<ArgumentException>(() => new FuelConsumedEvent(eventId, default, shipA, 1, 0, 1));
        Assert.Throws<ArgumentException>(() => new FuelConsumedEvent(eventId, nonUtc, default, 1, 0, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new FuelConsumedEvent(eventId, nonUtc, shipA, -1, 0, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new FuelConsumedEvent(eventId, nonUtc, shipA, 1, 0, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new FuelConsumedEvent(eventId, nonUtc, shipA, 1, -1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new FuelConsumedEvent(eventId, nonUtc, shipA, 1, 2, 1));

        FuelRefilledEvent fuelRefilled = new(eventId, nonUtc, shipA, 2, 2, 10);
        Assert.Equal(TimeSpan.Zero, fuelRefilled.OccurredAtUtc.Offset);
        Assert.Equal(fuelRefilled, JsonSerializer.Deserialize<FuelRefilledEvent>(JsonSerializer.Serialize(fuelRefilled, options), options));
        Assert.Throws<ArgumentException>(() => new FuelRefilledEvent(Guid.Empty, nonUtc, shipA, 1, 1, 1));
        Assert.Throws<ArgumentException>(() => new FuelRefilledEvent(eventId, default, shipA, 1, 1, 1));
        Assert.Throws<ArgumentException>(() => new FuelRefilledEvent(eventId, nonUtc, default, 1, 1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new FuelRefilledEvent(eventId, nonUtc, shipA, 0, 1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new FuelRefilledEvent(eventId, nonUtc, shipA, 1, 0, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new FuelRefilledEvent(eventId, nonUtc, shipA, 1, -1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new FuelRefilledEvent(eventId, nonUtc, shipA, 1, 2, 1));

        MoveBlockedByFuelEvent moveBlocked = new(eventId, nonUtc, sessionId, 0, fleetId, shipA, 2, 0);
        Assert.Equal(TimeSpan.Zero, moveBlocked.OccurredAtUtc.Offset);
        Assert.Equal(moveBlocked, JsonSerializer.Deserialize<MoveBlockedByFuelEvent>(JsonSerializer.Serialize(moveBlocked, options), options));
        Assert.Throws<ArgumentException>(() => new MoveBlockedByFuelEvent(Guid.Empty, nonUtc, sessionId, 0, fleetId, shipA, 1, 0));
        Assert.Throws<ArgumentException>(() => new MoveBlockedByFuelEvent(eventId, default, sessionId, 0, fleetId, shipA, 1, 0));
        Assert.Throws<ArgumentException>(() => new MoveBlockedByFuelEvent(eventId, nonUtc, default, 0, fleetId, shipA, 1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MoveBlockedByFuelEvent(eventId, nonUtc, sessionId, -1, fleetId, shipA, 1, 0));
        Assert.Throws<ArgumentException>(() => new MoveBlockedByFuelEvent(eventId, nonUtc, sessionId, 0, default, shipA, 1, 0));
        Assert.Throws<ArgumentException>(() => new MoveBlockedByFuelEvent(eventId, nonUtc, sessionId, 0, fleetId, default, 1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MoveBlockedByFuelEvent(eventId, nonUtc, sessionId, 0, fleetId, shipA, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MoveBlockedByFuelEvent(eventId, nonUtc, sessionId, 0, fleetId, shipA, 1, -1));

        RotateBlockedByFuelEvent rotateBlocked = new(eventId, nonUtc, sessionId, 0, fleetId, shipA, 1, 4_294_967_296L, 0);
        Assert.Equal(TimeSpan.Zero, rotateBlocked.OccurredAtUtc.Offset);
        Assert.Equal(rotateBlocked, JsonSerializer.Deserialize<RotateBlockedByFuelEvent>(JsonSerializer.Serialize(rotateBlocked, options), options));
        Assert.Throws<ArgumentException>(() => new RotateBlockedByFuelEvent(Guid.Empty, nonUtc, sessionId, 0, fleetId, shipA, 1, 1, 0));
        Assert.Throws<ArgumentException>(() => new RotateBlockedByFuelEvent(eventId, default, sessionId, 0, fleetId, shipA, 1, 1, 0));
        Assert.Throws<ArgumentException>(() => new RotateBlockedByFuelEvent(eventId, nonUtc, default, 0, fleetId, shipA, 1, 1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RotateBlockedByFuelEvent(eventId, nonUtc, sessionId, -1, fleetId, shipA, 1, 1, 0));
        Assert.Throws<ArgumentException>(() => new RotateBlockedByFuelEvent(eventId, nonUtc, sessionId, 0, default, shipA, 1, 1, 0));
        Assert.Throws<ArgumentException>(() => new RotateBlockedByFuelEvent(eventId, nonUtc, sessionId, 0, fleetId, default, 1, 1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RotateBlockedByFuelEvent(eventId, nonUtc, sessionId, 0, fleetId, shipA, 0, 1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RotateBlockedByFuelEvent(eventId, nonUtc, sessionId, 0, fleetId, shipA, 1, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RotateBlockedByFuelEvent(eventId, nonUtc, sessionId, 0, fleetId, shipA, 1, 1, -1));

        AmmoConsumedEvent ammoConsumed = new(eventId, nonUtc, shipA, 1, 0, 2);
        Assert.Equal(TimeSpan.Zero, ammoConsumed.OccurredAtUtc.Offset);
        Assert.Equal(ammoConsumed, JsonSerializer.Deserialize<AmmoConsumedEvent>(JsonSerializer.Serialize(ammoConsumed, options), options));
        Assert.Throws<ArgumentException>(() => new AmmoConsumedEvent(Guid.Empty, nonUtc, shipA, 1, 0, 1));
        Assert.Throws<ArgumentException>(() => new AmmoConsumedEvent(eventId, default, shipA, 1, 0, 1));
        Assert.Throws<ArgumentException>(() => new AmmoConsumedEvent(eventId, nonUtc, default, 1, 0, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AmmoConsumedEvent(eventId, nonUtc, shipA, 0, 0, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AmmoConsumedEvent(eventId, nonUtc, shipA, 1, 0, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AmmoConsumedEvent(eventId, nonUtc, shipA, 1, -1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AmmoConsumedEvent(eventId, nonUtc, shipA, 1, 2, 1));

        MissileLaunchBlockedByEmptyAmmoEvent ammoBlocked = new(eventId, nonUtc, sessionId, 0, fleetId, shipA, null);
        Assert.Equal(TimeSpan.Zero, ammoBlocked.OccurredAtUtc.Offset);
        Assert.Equal(ammoBlocked, JsonSerializer.Deserialize<MissileLaunchBlockedByEmptyAmmoEvent>(JsonSerializer.Serialize(ammoBlocked, options), options));
        Assert.Throws<ArgumentException>(() => new MissileLaunchBlockedByEmptyAmmoEvent(Guid.Empty, nonUtc, sessionId, 0, fleetId, shipA, null));
        Assert.Throws<ArgumentException>(() => new MissileLaunchBlockedByEmptyAmmoEvent(eventId, default, sessionId, 0, fleetId, shipA, null));
        Assert.Throws<ArgumentException>(() => new MissileLaunchBlockedByEmptyAmmoEvent(eventId, nonUtc, default, 0, fleetId, shipA, null));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MissileLaunchBlockedByEmptyAmmoEvent(eventId, nonUtc, sessionId, -1, fleetId, shipA, null));
        Assert.Throws<ArgumentException>(() => new MissileLaunchBlockedByEmptyAmmoEvent(eventId, nonUtc, sessionId, 0, default, shipA, null));
        Assert.Throws<ArgumentException>(() => new MissileLaunchBlockedByEmptyAmmoEvent(eventId, nonUtc, sessionId, 0, fleetId, default, null));
        Assert.Throws<ArgumentException>(() => new MissileLaunchBlockedByEmptyAmmoEvent(eventId, nonUtc, sessionId, 0, fleetId, shipA, default(WeaponTypeId)));
    }

    private static ShipClass CreateShipClass(int fuelCapacity, int ammoCapacity, double speed = 5.0)
    {
        ShipClass shipClass = ShipClass.Create(
            ShipClassId.Create("corvette"),
            "Corvette",
            maxHull: 100,
            maxShield: 20,
            speed: speed,
            hitboxRadius: 2.0,
            baseFuelCapacity: fuelCapacity,
            baseAmmoCapacity: ammoCapacity).Value;
        return shipClass.Publish().Value;
    }

    private static WeaponCatalog CreateWeaponCatalog(TimeProvider clock)
    {
        WeaponCatalog catalog = new(clock);
        WeaponType torpedo = WeaponType.Create(
            TorpedoId,
            "Torpedo",
            damage: 25,
            missileSpeed: 15.0,
            blastRadius: 1.5,
            cooldownTicks: 0).Value;
        _ = catalog.RegisterAndPublish(torpedo);
        return catalog;
    }

    private static FleetComposition BuildSingleShipComposition(
        FleetId fleetId,
        PlayerId playerId,
        ShipId shipId,
        ShipClass shipClass,
        Vector2D position,
        DiscreteAngle heading)
    {
        FleetCompositionBuilder builder = new();
        _ = builder
            .ForFleet(fleetId, playerId)
            .WithinBounds(Arena)
            .AddShip(shipId, shipClass, position, heading);
        return builder.Build().Value;
    }

    private static BattleActionContext CreateActionContext(
        ShipId shipId,
        string actionType,
        List<IDomainEvent> eventSink,
        RotationDirection? rotationDirection = null,
        int rotationSteps = 0,
        WeaponTypeId? weaponTypeId = null)
    {
        FleetId fleetId = FleetId.New();
        ShipTelemetry telemetry = new(
            shipId,
            fleetId,
            ShipClassId.Create("corvette"),
            Vector2D.Zero,
            DiscreteAngle.Create(0, 8).Value,
            5.0,
            HitPoints.Full(10).Value,
            HitPoints.Full(50).Value,
            ShipStatus.Alive);

        return new BattleActionContext(
            SessionId.New(),
            tickNumber: 1,
            fleetId,
            shipId,
            actionType,
            telemetry,
            BaseTimestamp,
            eventSink.Add,
            rotationDirection,
            rotationSteps,
            weaponTypeId);
    }

    [Fact]
    public void FuelZeroRotateCostAndShipAmmoBayRefill_ShouldSkipZeroConsumptionAndClampAmmoRefills()
    {
        FixedTimeProvider clock = new(BaseTimestamp);
        ShipId shipId = ShipId.New();

        // FuelConsumptionInterceptor skips 0-cost rotate without emitting FuelConsumedEvent
        ShipFuelRegistry fuelRegistry = new();
        ShipFuelTank tank = ShipFuelTank.Create(shipId, capacity: 20, initialBalance: 10, clock).Value;
        Assert.True(fuelRegistry.Register(tank).IsSuccess);
        FuelConsumptionConfig freeRotateConfig = FuelConsumptionConfig.Create(moveCost: 2, rotateCostPerStep: 0).Value;
        FuelConsumptionInterceptor interceptor = FuelRulePlugin.Create(fuelRegistry, freeRotateConfig).Value.Interceptor;

        List<IDomainEvent> events = [];
        BattleActionContext rotateCtx = CreateActionContext(
            shipId,
            RotateShipCommand.CanonicalType,
            events,
            rotationDirection: RotationDirection.Clockwise,
            rotationSteps: 1);
        Assert.True(interceptor.BeforeAction(rotateCtx).IsAllowed);
        interceptor.AfterActionCommitted(rotateCtx);
        Assert.Equal(10, tank.Balance);
        Assert.Empty(events);

        // ShipAmmoBay.Refill validation, partial refill, and clamp to capacity
        ShipAmmoBay bay = ShipAmmoBay.Create(shipId, capacity: 10, initialCount: 4, clock).Value;
        Assert.Equal("AmmoBay.InvalidRefillAmount", bay.Refill(0).Error!.Code);
        Assert.Equal("AmmoBay.InvalidRefillAmount", bay.Refill(-2).Error!.Code);

        DomainResult<int> partialRefill = bay.Refill(3);
        Assert.True(partialRefill.IsSuccess);
        Assert.Equal(3, partialRefill.Value);
        Assert.Equal(7, bay.Count);

        DomainResult<int> clampedRefill = bay.Refill(20);
        Assert.True(clampedRefill.IsSuccess);
        Assert.Equal(3, clampedRefill.Value);
        Assert.Equal(10, bay.Count);
    }

    private sealed class DelegateBot(Func<BotDecisionContext, IReadOnlyList<IBattleCommand>> selector) : IBotCommandSource
    {
        public IReadOnlyList<IBattleCommand> GetCommands(BotDecisionContext context)
        {
            return selector(context);
        }
    }
}
