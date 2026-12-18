using System.Diagnostics.CodeAnalysis;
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
using SpaceBattle.Rules.Refueling;
using SpaceBattle.Rules.Resources;

namespace SpaceBattle.Rules.Tests;

public sealed class RefuelerAutopilotTests
{
    private static readonly DateTimeOffset BaseTimestamp = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);
    private static readonly SectorBounds Arena = SectorBounds.CreateFromSize(200.0, 200.0).Value;

    [Fact]
    public void RefuelerIdAndConfig_ShouldValidateCompareAndRoundTripJson()
    {
        RefuelerId empty = default;
        Assert.True(empty.IsEmpty);
        Assert.Equal(Guid.Empty, empty.Value);

        RefuelerId generated = RefuelerId.New();
        Assert.False(generated.IsEmpty);

        Assert.Throws<ArgumentException>(() => RefuelerId.From(Guid.Empty));
        Assert.Throws<ArgumentNullException>(() => RefuelerId.Parse(null!));
        Assert.Throws<ArgumentException>(() => RefuelerId.Parse("   "));

        RefuelerId low = RefuelerId.Parse("11111111-0000-0000-0000-000000000001");
        RefuelerId lowCopy = RefuelerId.From(low.Value);
        RefuelerId high = RefuelerId.Parse("22222222-0000-0000-0000-000000000002");
        RefuelerId highCopy = RefuelerId.From(high.Value);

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

        string idJson = JsonSerializer.Serialize(low);
        Assert.Equal($"\"{low}\"", idJson);
        Assert.Equal(low, JsonSerializer.Deserialize<RefuelerId>(idJson));

        Dictionary<RefuelerId, int> keyedMap = new() { [low] = 3, [high] = 5 };
        Dictionary<RefuelerId, int>? restoredMap = JsonSerializer.Deserialize<Dictionary<RefuelerId, int>>(
            JsonSerializer.Serialize(keyedMap));
        Assert.NotNull(restoredMap);
        Assert.Equal(3, restoredMap[low]);
        Assert.Equal(5, restoredMap[high]);

        Assert.Throws<JsonException>(() => JsonSerializer.Serialize(default(RefuelerId)));
        Assert.Throws<JsonException>(() => JsonSerializer.Serialize(new Dictionary<RefuelerId, int> { [default] = 1 }));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<RefuelerId>("123"));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<RefuelerId>("\"not-a-guid\""));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<RefuelerId>($"\"{Guid.Empty}\""));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Dictionary<RefuelerId, int>>("{\"bad\": 1}"));

        // RefuelerConfig validation & JSON round-trip.
        RefuelerConfig uninitialized = default;
        Assert.False(uninitialized.IsInitialized);
        Assert.True(RefuelerConfig.Standard.IsInitialized);

        Assert.Equal("RefuelerConfig.InvalidFuelCapacity", RefuelerConfig.Create(0, 8.0, 5.0, 5, 0.5, 3, 2).Error!.Code);
        Assert.Equal("RefuelerConfig.InvalidDockingRadius", RefuelerConfig.Create(40, 0.0, 5.0, 5, 0.5, 3, 2).Error!.Code);
        Assert.Equal("RefuelerConfig.InvalidDockingRadius", RefuelerConfig.Create(40, double.NaN, 5.0, 5, 0.5, 3, 2).Error!.Code);
        Assert.Equal("RefuelerConfig.InvalidSpeed", RefuelerConfig.Create(40, 8.0, 0.0, 5, 0.5, 3, 2).Error!.Code);
        Assert.Equal("RefuelerConfig.InvalidSpeed", RefuelerConfig.Create(40, 8.0, double.PositiveInfinity, 5, 0.5, 3, 2).Error!.Code);
        Assert.Equal("RefuelerConfig.InvalidTransferPortion", RefuelerConfig.Create(40, 8.0, 5.0, 0, 0.5, 3, 2).Error!.Code);
        Assert.Equal("RefuelerConfig.InvalidLowFuelThresholdRatio", RefuelerConfig.Create(40, 8.0, 5.0, 5, 0.0, 3, 2).Error!.Code);
        Assert.Equal("RefuelerConfig.InvalidLowFuelThresholdRatio", RefuelerConfig.Create(40, 8.0, 5.0, 5, 1.1, 3, 2).Error!.Code);
        Assert.Equal("RefuelerConfig.InvalidLowFuelThresholdRatio", RefuelerConfig.Create(40, 8.0, 5.0, 5, double.NaN, 3, 2).Error!.Code);
        Assert.Equal("RefuelerConfig.InvalidMaxApproachTicks", RefuelerConfig.Create(40, 8.0, 5.0, 5, 0.5, 0, 2).Error!.Code);
        Assert.Equal("RefuelerConfig.InvalidCooldownTicks", RefuelerConfig.Create(40, 8.0, 5.0, 5, 0.5, 3, 0).Error!.Code);

        string configJson = JsonSerializer.Serialize(RefuelerConfig.Standard);
        Assert.Equal(RefuelerConfig.Standard, JsonSerializer.Deserialize<RefuelerConfig>(configJson));
        Assert.Throws<JsonException>(() => JsonSerializer.Serialize(uninitialized));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<RefuelerConfig>(
            "{\"FuelCapacity\":0,\"DockingRadius\":8,\"Speed\":6,\"TransferPortion\":10,\"LowFuelThresholdRatio\":0.5,\"MaxApproachTicks\":4,\"CooldownTicks\":3}"));
    }

    [Fact]
    public void RefuelerUnit_ShouldEnforceDockingRadiusMovementAndFuelInvariants()
    {
        FixedTimeProvider clock = new(BaseTimestamp);
        RefuelerId refuelerId = RefuelerId.New();
        FleetId fleetId = FleetId.New();
        Vector2D origin = Vector2D.Create(10.0, 10.0).Value;
        RefuelerConfig config = RefuelerConfig.Create(
            fuelCapacity: 15,
            dockingRadius: 8.0,
            speed: 5.0,
            transferPortion: 10,
            lowFuelThresholdRatio: 0.5,
            maxApproachTicks: 3,
            cooldownTicks: 2).Value;

        Assert.Throws<ArgumentNullException>(() => RefuelerUnit.Create(refuelerId, fleetId, origin, config, 10, null!));
        Assert.Equal("Refueler.EmptyId", RefuelerUnit.Create(default, fleetId, origin, config, 10, clock).Error!.Code);
        Assert.Equal("Refueler.EmptyFleetId", RefuelerUnit.Create(refuelerId, default, origin, config, 10, clock).Error!.Code);
        Assert.Equal("Refueler.UninitializedConfig", RefuelerUnit.Create(refuelerId, fleetId, origin, default, 10, clock).Error!.Code);
        Assert.Equal("Refueler.UninitializedConfig", RefuelerUnit.CreateFull(refuelerId, fleetId, origin, default, clock).Error!.Code);
        Assert.Equal("Refueler.InvalidInitialFuel", RefuelerUnit.Create(refuelerId, fleetId, origin, config, -1, clock).Error!.Code);
        Assert.Equal("Refueler.InvalidInitialFuel", RefuelerUnit.Create(refuelerId, fleetId, origin, config, 16, clock).Error!.Code);

        RefuelerUnit unit = RefuelerUnit.CreateFull(refuelerId, fleetId, origin, config, clock).Value;
        Assert.Equal(refuelerId, unit.Id);
        Assert.Equal(fleetId, unit.FleetId);
        Assert.Equal(origin, unit.Position);
        Assert.Equal(15, unit.FuelReserve);
        Assert.Equal(RefuelerStateKind.Idle, unit.StateKind);
        Assert.Null(unit.CurrentTargetShipId);
        Assert.Equal(0, unit.ApproachTicksElapsed);
        Assert.Equal(0, unit.CooldownRemainingTicks);
        Assert.Equal(0, unit.TotalFuelTransferred);
        Assert.Equal(0, unit.CompletedTransfersCount);
        Assert.Equal(0, unit.AbortedAttemptsCount);
        Assert.IsNotType<List<IDomainEvent>>(unit.DomainEvents);

        // MoveTowards validation, zero distance, partial step, exact arrival, and boundary clamping.
        Assert.Equal("Refueler.InvalidSectorBounds", unit.MoveTowards(Vector2D.Create(20.0, 10.0).Value, default).Error!.Code);
        Assert.False(unit.MoveTowards(origin, Arena).Value);
        Assert.Empty(unit.DomainEvents);

        Assert.True(unit.MoveTowards(Vector2D.Create(22.0, 10.0).Value, Arena).Value);
        Assert.Equal(Vector2D.Create(15.0, 10.0).Value, unit.Position);
        RefuelerMovedEvent moved = Assert.IsType<RefuelerMovedEvent>(Assert.Single(unit.DomainEvents));
        Assert.Equal(origin, moved.PreviousPosition);
        Assert.Equal(Vector2D.Create(15.0, 10.0).Value, moved.NewPosition);

        Assert.True(unit.MoveTowards(Vector2D.Create(18.0, 10.0).Value, Arena).Value);
        Assert.Equal(Vector2D.Create(18.0, 10.0).Value, unit.Position);

        // Clamp against sector boundary and verify no-op when already pinned at the edge.
        RefuelerUnit borderUnit = RefuelerUnit.CreateFull(
            RefuelerId.New(), fleetId, Vector2D.Create(200.0, 100.0).Value, config, clock).Value;
        Assert.False(borderUnit.MoveTowards(Vector2D.Create(250.0, 100.0).Value, Arena).Value);
        Assert.Equal(Vector2D.Create(200.0, 100.0).Value, borderUnit.Position);

        unit.ClearDomainEvents();
        Assert.Empty(unit.DomainEvents);

        // TransferFuelTo: strict Dist <= R_dock invariant and fuel reserve / tank capacity bounds.
        ShipFuelTank targetTank = ShipFuelTank.Create(ShipId.New(), capacity: 20, initialBalance: 2, clock).Value;
        Assert.Throws<ArgumentNullException>(() => unit.TransferFuelTo(null!, 1.0));
        Assert.Equal("Refueler.InvalidDistance", unit.TransferFuelTo(targetTank, -0.1).Error!.Code);
        Assert.Equal("Refueler.InvalidDistance", unit.TransferFuelTo(targetTank, double.NaN).Error!.Code);
        Assert.Equal("Refueler.OutOfDockingRange", unit.TransferFuelTo(targetTank, 8.01).Error!.Code);
        Assert.Equal(15, unit.FuelReserve);
        Assert.Equal(2, targetTank.Balance);

        // Transfer at exact R_dock boundary succeeds (10 transferred -> reserve 5, target 12).
        DomainResult<int> firstTransfer = unit.TransferFuelTo(targetTank, 8.0);
        Assert.True(firstTransfer.IsSuccess);
        Assert.Equal(10, firstTransfer.Value);
        Assert.Equal(5, unit.FuelReserve);
        Assert.Equal(12, targetTank.Balance);
        Assert.Equal(10, unit.TotalFuelTransferred);
        Assert.Equal(1, unit.CompletedTransfersCount);

        // Second transfer is capped by remaining reserve (5 transferred -> reserve 0, target 17).
        DomainResult<int> secondTransfer = unit.TransferFuelTo(targetTank, 2.0);
        Assert.True(secondTransfer.IsSuccess);
        Assert.Equal(5, secondTransfer.Value);
        Assert.Equal(0, unit.FuelReserve);
        Assert.Equal(17, targetTank.Balance);

        // Empty reserve fails.
        Assert.Equal("Refueler.EmptyReserve", unit.TransferFuelTo(targetTank, 1.0).Error!.Code);

        // Full target tank fails.
        ShipFuelTank fullTank = ShipFuelTank.CreateFull(ShipId.New(), capacity: 10, clock).Value;
        Assert.Equal("Refueler.TargetTankFull", borderUnit.TransferFuelTo(fullTank, 1.0).Error!.Code);

        RefuelerTelemetry telemetry = unit.ToTelemetry();
        Assert.Equal(refuelerId, telemetry.RefuelerId);
        Assert.Equal(15, telemetry.TotalFuelTransferred);
        Assert.Equal(2, telemetry.CompletedTransfersCount);
    }

    [Fact]
    public void LowestFuelTargetSelector_ShouldRankByFuelRatioDistanceAndCanonicalShipId()
    {
        FixedTimeProvider clock = new(BaseTimestamp);
        FleetId fleetId = FleetId.New();
        RefuelerUnit unit = RefuelerUnit.CreateFull(
            RefuelerId.New(), fleetId, Vector2D.Zero, RefuelerConfig.Standard, clock).Value;
        LowestFuelTargetSelector selector = new();

        Assert.Throws<ArgumentNullException>(() => selector.SelectTarget(null!, []));
        Assert.Throws<ArgumentNullException>(() => selector.SelectTarget(unit, null!));
        Assert.Null(selector.SelectTarget(unit, []));

        ShipId id1 = ShipId.Parse("11111111-0000-0000-0000-000000000001");
        ShipId id2 = ShipId.Parse("22222222-0000-0000-0000-000000000002");
        ShipId id3 = ShipId.Parse("33333333-0000-0000-0000-000000000003");
        ShipId id4 = ShipId.Parse("44444444-0000-0000-0000-000000000004");

        // Above threshold (> 0.5) and null entry are ignored.
        RefuelingTargetCandidate aboveThreshold = new(id4, fleetId, Vector2D.Create(1.0, 0.0).Value, 6, 10, 1.0);
        Assert.Null(selector.SelectTarget(unit, [null!, aboveThreshold]));

        // Lowest fuel ratio wins regardless of distance.
        RefuelingTargetCandidate higherRatioCloser = new(id1, fleetId, Vector2D.Create(2.0, 0.0).Value, 4, 10, 2.0);
        RefuelingTargetCandidate lowerRatioFarther = new(id3, fleetId, Vector2D.Create(30.0, 0.0).Value, 2, 10, 30.0);
        RefuelingTargetCandidate? chosenRatio = selector.SelectTarget(unit, [higherRatioCloser, lowerRatioFarther]);
        Assert.Equal(id3, chosenRatio!.ShipId);

        // Equal fuel ratio -> closer distance wins.
        RefuelingTargetCandidate equalRatioFar = new(id1, fleetId, Vector2D.Create(25.0, 0.0).Value, 2, 10, 25.0);
        RefuelingTargetCandidate equalRatioNear = new(id3, fleetId, Vector2D.Create(10.0, 0.0).Value, 2, 10, 10.0);
        RefuelingTargetCandidate? chosenDistance = selector.SelectTarget(unit, [equalRatioFar, equalRatioNear]);
        Assert.Equal(id3, chosenDistance!.ShipId);

        // Equal fuel ratio and equal distance -> deterministic canonical ShipId ASC tie-breaker.
        RefuelingTargetCandidate tieHigh = new(id2, fleetId, Vector2D.Create(10.0, 0.0).Value, 2, 10, 10.0);
        RefuelingTargetCandidate tieLow = new(id1, fleetId, Vector2D.Create(0.0, 10.0).Value, 2, 10, 10.0);
        Assert.Equal(id1, selector.SelectTarget(unit, [tieHigh, tieLow])!.ShipId);
        Assert.Equal(id1, selector.SelectTarget(unit, [tieLow, tieHigh])!.ShipId);
    }

    [Fact]
    public void RefuelerFsmAndAutopilot_ShouldCoverAllStateTransitionsAbortReasonsAndPluginGuards()
    {
        FixedTimeProvider clock = new(BaseTimestamp);
        ShipFuelRegistry fuelRegistry = new();
        LowestFuelTargetSelector selector = new();

        Assert.Throws<ArgumentNullException>(() => new RefuelerAutopilot(null!, selector));
        Assert.Throws<ArgumentNullException>(() => new RefuelerAutopilot(fuelRegistry, null!));
        Assert.Throws<ArgumentNullException>(() => new RefuelerTickPhaseHook(null!));
        Assert.Throws<ArgumentNullException>(() => RefuelerRulePlugin.Create(null!));

        RefuelerAutopilot autopilot = new(fuelRegistry, selector);
        Assert.Throws<ArgumentNullException>(() => autopilot.RegisterUnit(null!));
        Assert.Throws<ArgumentNullException>(() => autopilot.Advance(null!));
        Assert.Equal("RefuelerRulePlugin.EmptyRuleId", RefuelerRulePlugin.Create(autopilot, ruleId: default(RuleId)).Error!.Code);

        RefuelerRulePlugin defaultPlugin = RefuelerRulePlugin.Create(autopilot).Value;
        Assert.Equal(RefuelerRulePlugin.DefaultRuleId, defaultPlugin.Id);
        Assert.Equal(RefuelerRulePlugin.DefaultPriority, defaultPlugin.Priority);
        Assert.Same(autopilot, defaultPlugin.Autopilot);
        Assert.Null(defaultPlugin.ActionInterceptor);
        Assert.Same(defaultPlugin.Hook, defaultPlugin.TickPhaseHook);
        Assert.Empty(defaultPlugin.CaptureMonitor(0).Refuelers);

        RuleId customRuleId = RuleId.Create("rules.refueler.custom");
        RefuelerRulePlugin customPlugin = RefuelerRulePlugin.Create(autopilot, customRuleId, priority: 55).Value;
        Assert.Equal(customRuleId, customPlugin.Id);
        Assert.Equal(55, customPlugin.Priority);

        Assert.Throws<ArgumentNullException>(() => defaultPlugin.Hook.OnTickPhase(null!));

        // Empty autopilot advances cleanly; non-EnvironmentMovement phases are ignored.
        StubTickPhaseContext emptyEnvCtx = new(TickPhase.EnvironmentMovement, 1, Arena, []);
        defaultPlugin.Hook.OnTickPhase(emptyEnvCtx);
        defaultPlugin.Hook.OnTickPhase(new StubTickPhaseContext(TickPhase.TickStart, 1, Arena, []));
        Assert.Empty(emptyEnvCtx.RecordedEvents);

        // Register two units in reverse RefuelerId order -> verify canonical ordering & duplicate rejection.
        FleetId fleetId = FleetId.New();
        FleetId missingFleetId = FleetId.New();
        RefuelerId lowRefId = RefuelerId.Parse("11111111-0000-0000-0000-000000000001");
        RefuelerId highRefId = RefuelerId.Parse("22222222-0000-0000-0000-000000000002");
        RefuelerConfig fastConfig = RefuelerConfig.Create(
            fuelCapacity: 20,
            dockingRadius: 6.0,
            speed: 5.0,
            transferPortion: 10,
            lowFuelThresholdRatio: 0.6,
            maxApproachTicks: 2,
            cooldownTicks: 2).Value;

        RefuelerUnit emptyUnit = RefuelerUnit.Create(highRefId, missingFleetId, Vector2D.Zero, fastConfig, initialFuelReserve: 0, clock).Value;
        RefuelerUnit activeUnit = RefuelerUnit.CreateFull(lowRefId, fleetId, Vector2D.Create(10.0, 50.0).Value, fastConfig, clock).Value;
        Assert.True(autopilot.RegisterUnit(emptyUnit).IsSuccess);
        Assert.Equal("RefuelerAutopilot.DuplicateRefuelerId", autopilot.RegisterUnit(emptyUnit).Error!.Code);
        Assert.True(autopilot.RegisterUnit(activeUnit).IsSuccess);
        Assert.IsNotType<List<RefuelerUnit>>(autopilot.Units);
        Assert.Equal([lowRefId, highRefId], autopilot.Units.Select(static u => u.Id).ToArray());
        Assert.True(autopilot.TryGetUnit(lowRefId, out RefuelerUnit? foundUnit));
        Assert.Same(activeUnit, foundUnit);
        Assert.False(autopilot.TryGetUnit(RefuelerId.New(), out _));

        // 1) Missing allied fleet & empty refueler stay Idle.
        StubTickPhaseContext noFleetCtx = new(TickPhase.EnvironmentMovement, 1, Arena, []);
        autopilot.Advance(noFleetCtx);
        Assert.Equal(RefuelerStateKind.Idle, activeUnit.StateKind);
        Assert.Equal(RefuelerStateKind.Idle, emptyUnit.StateKind);

        // 2) Candidate filtering: dead ship, unregistered tank, zero-capacity tank, full tank -> no eligible target -> stays Idle.
        ShipId deadShipId = ShipId.New();
        ShipId noTankShipId = ShipId.New();
        ShipId zeroCapShipId = ShipId.New();
        ShipId fullTankShipId = ShipId.New();
        ShipId targetShipId = ShipId.New();

        FleetAggregate fleet = CreateMultiShipFleet(
            fleetId,
            PlayerId.New(),
            [
                (deadShipId, Vector2D.Create(10.0, 10.0).Value),
                (noTankShipId, Vector2D.Create(20.0, 10.0).Value),
                (zeroCapShipId, Vector2D.Create(30.0, 10.0).Value),
                (fullTankShipId, Vector2D.Create(40.0, 10.0).Value),
                (targetShipId, Vector2D.Create(12.0, 50.0).Value),
            ],
            clock);
        Assert.True(fleet.ApplyDamageToShip(deadShipId, 0, 1000).IsSuccess);
        Assert.True(fuelRegistry.Register(ShipFuelTank.Create(zeroCapShipId, capacity: 0, initialBalance: 0, clock).Value).IsSuccess);
        Assert.True(fuelRegistry.Register(ShipFuelTank.CreateFull(fullTankShipId, capacity: 10, clock).Value).IsSuccess);
        ShipFuelTank targetTank = ShipFuelTank.Create(targetShipId, capacity: 20, initialBalance: 20, clock).Value;
        Assert.True(fuelRegistry.Register(targetTank).IsSuccess);

        autopilot.Advance(new StubTickPhaseContext(TickPhase.EnvironmentMovement, 2, Arena, [fleet]));
        Assert.Equal(RefuelerStateKind.Idle, activeUnit.StateKind);

        // 3) Idle -> Docking directly (dist = 2 <= R_dock = 6), then target refilled externally -> Docking aborts with TargetNoLongerNeedsFuel!
        Assert.True(targetTank.Consume(15).IsSuccess);
        targetTank.ClearDomainEvents();
        StubTickPhaseContext acquireDirectCtx = new(TickPhase.EnvironmentMovement, 3, Arena, [fleet]);
        autopilot.Advance(acquireDirectCtx);
        Assert.Equal(RefuelerStateKind.Docking, activeUnit.StateKind);
        Assert.Single(acquireDirectCtx.RecordedEvents.OfType<RefuelerTargetAcquiredEvent>());

        Assert.True(targetTank.Refill(15).IsSuccess);
        targetTank.ClearDomainEvents();
        StubTickPhaseContext dockingAbortCtx = new(TickPhase.EnvironmentMovement, 4, Arena, [fleet]);
        autopilot.Advance(dockingAbortCtx);
        Assert.Equal(RefuelerStateKind.Idle, activeUnit.StateKind);
        RefuelerApproachAbortedEvent dockingNoNeed = Assert.Single(dockingAbortCtx.RecordedEvents.OfType<RefuelerApproachAbortedEvent>());
        Assert.Equal(RefuelerAbortReason.TargetNoLongerNeedsFuel, dockingNoNeed.Reason);

        // 4) Docking -> target moves out of range (Dist > R_dock) -> Approaching (tick 1 miss) -> still out of range -> OutOfRange livelock break!
        Assert.True(targetTank.Consume(15).IsSuccess);
        targetTank.ClearDomainEvents();
        autopilot.Advance(new StubTickPhaseContext(TickPhase.EnvironmentMovement, 5, Arena, [fleet]));
        Assert.Equal(RefuelerStateKind.Docking, activeUnit.StateKind);

        // Move target ship far away (speed 10 > R_dock = 6) before Docking step -> returns to Approaching with 1 miss.
        Assert.True(fleet.TryGetShip(targetShipId, out SpaceShip? targetShip));
        Assert.True(targetShip.MoveStraight().IsSuccess); // x: 12 -> 22 (dist = 12 > 6)
        autopilot.Advance(new StubTickPhaseContext(TickPhase.EnvironmentMovement, 6, Arena, [fleet]));
        Assert.Equal(RefuelerStateKind.Approaching, activeUnit.StateKind);
        Assert.Equal(1, activeUnit.ApproachTicksElapsed);

        // Next tick target moves away again: activeUnit moves 10->15, target at 32 (dist = 17 > 6) -> ApproachTicksElapsed = 2 >= MaxApproachTicks -> Cooldown!
        Assert.True(targetShip.MoveStraight().IsSuccess); // x: 22 -> 32
        StubTickPhaseContext approachTimeoutCtx = new(TickPhase.EnvironmentMovement, 7, Arena, [fleet]);
        autopilot.Advance(approachTimeoutCtx);
        Assert.Equal(RefuelerStateKind.Cooldown, activeUnit.StateKind);
        Assert.Equal(2, approachTimeoutCtx.RecordedEvents.Count);
        Assert.IsType<RefuelerMovedEvent>(approachTimeoutCtx.RecordedEvents[0]);
        RefuelerApproachAbortedEvent timeoutAbort = Assert.IsType<RefuelerApproachAbortedEvent>(approachTimeoutCtx.RecordedEvents[1]);
        Assert.Equal(RefuelerAbortReason.ApproachTimeout, timeoutAbort.Reason);

        // 5) Docking abort with OutOfRange when MaxApproachTicks is hit directly in DockingState (MaxApproachTicks = 1)
        //    + verify int.MaxValue CooldownTicks does not wrap negative and bypass HS-8 per-target cooldown.
        RefuelerConfig strictConfig = RefuelerConfig.Create(20, 6.0, 5.0, 10, 0.6, maxApproachTicks: 1, cooldownTicks: int.MaxValue).Value;
        RefuelerUnit strictUnit = RefuelerUnit.CreateFull(RefuelerId.New(), fleetId, Vector2D.Create(32.0, 50.0).Value, strictConfig, clock).Value;
        RefuelerAutopilot strictAutopilot = new(fuelRegistry, selector);
        Assert.True(strictAutopilot.RegisterUnit(strictUnit).IsSuccess);

        strictAutopilot.Advance(new StubTickPhaseContext(TickPhase.EnvironmentMovement, 8, Arena, [fleet]));
        Assert.Equal(RefuelerStateKind.Docking, strictUnit.StateKind);
        Assert.True(targetShip.MoveStraight().IsSuccess); // x: 32 -> 42 (dist = 10 > 6)
        StubTickPhaseContext dockingOutOfRangeCtx = new(TickPhase.EnvironmentMovement, 9, Arena, [fleet]);
        strictAutopilot.Advance(dockingOutOfRangeCtx);
        Assert.Equal(RefuelerStateKind.Cooldown, strictUnit.StateKind);
        Assert.True(strictUnit.IsTargetOnCooldown(targetShipId, currentTick: 10));
        Assert.True(strictUnit.IsTargetOnCooldown(targetShipId, currentTick: int.MaxValue));
        Assert.Equal(RefuelerAbortReason.OutOfRange, Assert.Single(dockingOutOfRangeCtx.RecordedEvents.OfType<RefuelerApproachAbortedEvent>()).Reason);

        // 6) Transferring -> target flees out of range right before transfer -> OutOfRange abort (NO transfer occurs!).
        RefuelerUnit transferGuardUnit = RefuelerUnit.CreateFull(RefuelerId.New(), fleetId, Vector2D.Create(42.0, 50.0).Value, fastConfig, clock).Value;
        RefuelerAutopilot transferGuardAutopilot = new(fuelRegistry, selector);
        Assert.True(transferGuardAutopilot.RegisterUnit(transferGuardUnit).IsSuccess);

        transferGuardAutopilot.Advance(new StubTickPhaseContext(TickPhase.EnvironmentMovement, 10, Arena, [fleet])); // Idle -> Docking
        transferGuardAutopilot.Advance(new StubTickPhaseContext(TickPhase.EnvironmentMovement, 11, Arena, [fleet])); // Docking -> Transferring
        Assert.Equal(RefuelerStateKind.Transferring, transferGuardUnit.StateKind);

        Assert.True(targetShip.MoveStraight().IsSuccess); // x: 42 -> 52 (dist = 10 > 6)
        int balanceBefore = targetTank.Balance;
        StubTickPhaseContext transferAbortCtx = new(TickPhase.EnvironmentMovement, 12, Arena, [fleet]);
        transferGuardAutopilot.Advance(transferAbortCtx);
        Assert.Equal(RefuelerStateKind.Cooldown, transferGuardUnit.StateKind);
        Assert.Equal(balanceBefore, targetTank.Balance);
        Assert.Equal(RefuelerAbortReason.OutOfRange, Assert.Single(transferAbortCtx.RecordedEvents.OfType<RefuelerApproachAbortedEvent>()).Reason);

        // 7) Transferring aborts cleanly when target is destroyed, and Approaching aborts cleanly when refueler becomes empty or fleet missing.
        RefuelerUnit destroyGuardUnit = RefuelerUnit.CreateFull(RefuelerId.New(), fleetId, Vector2D.Create(52.0, 50.0).Value, fastConfig, clock).Value;
        RefuelerAutopilot destroyAutopilot = new(fuelRegistry, selector);
        Assert.True(destroyAutopilot.RegisterUnit(destroyGuardUnit).IsSuccess);
        destroyAutopilot.Advance(new StubTickPhaseContext(TickPhase.EnvironmentMovement, 13, Arena, [fleet])); // -> Docking
        destroyAutopilot.Advance(new StubTickPhaseContext(TickPhase.EnvironmentMovement, 14, Arena, [fleet])); // -> Transferring
        Assert.True(fleet.ApplyDamageToShip(targetShipId, 0, 1000).IsSuccess);
        StubTickPhaseContext destroyedAbortCtx = new(TickPhase.EnvironmentMovement, 15, Arena, [fleet]);
        destroyAutopilot.Advance(destroyedAbortCtx);
        Assert.Equal(RefuelerStateKind.Idle, destroyGuardUnit.StateKind);
        Assert.Equal(RefuelerAbortReason.TargetDestroyed, Assert.Single(destroyedAbortCtx.RecordedEvents.OfType<RefuelerApproachAbortedEvent>()).Reason);

        // Approaching -> RefuelerEmpty abort + Approaching -> TargetDestroyed when fleet disappears from context.
        ShipId shipForEmptyId = ShipId.New();
        FleetAggregate fleetTwo = CreateMultiShipFleet(fleetId, PlayerId.New(), [(shipForEmptyId, Vector2D.Create(80.0, 50.0).Value)], clock);
        ShipFuelTank tankTwo = ShipFuelTank.Create(shipForEmptyId, capacity: 20, initialBalance: 2, clock).Value;
        ShipFuelRegistry registryTwo = new();
        Assert.True(registryTwo.Register(tankTwo).IsSuccess);

        RefuelerUnit drainingUnit = RefuelerUnit.Create(RefuelerId.New(), fleetId, Vector2D.Create(10.0, 50.0).Value, fastConfig, initialFuelReserve: 5, clock).Value;
        RefuelerAutopilot drainingAutopilot = new(registryTwo, selector);
        Assert.True(drainingAutopilot.RegisterUnit(drainingUnit).IsSuccess);
        drainingAutopilot.Advance(new StubTickPhaseContext(TickPhase.EnvironmentMovement, 16, Arena, [fleetTwo])); // Idle -> Approaching
        Assert.Equal(RefuelerStateKind.Approaching, drainingUnit.StateKind);

        // Drain the refueler externally via a nearby dummy tank, then advance Approaching -> RefuelerEmpty.
        ShipFuelTank sinkTank = ShipFuelTank.Create(ShipId.New(), capacity: 20, initialBalance: 0, clock).Value;
        Assert.True(drainingUnit.TransferFuelTo(sinkTank, 1.0).IsSuccess);
        StubTickPhaseContext emptyAbortCtx = new(TickPhase.EnvironmentMovement, 17, Arena, [fleetTwo]);
        drainingAutopilot.Advance(emptyAbortCtx);
        Assert.Equal(RefuelerStateKind.Idle, drainingUnit.StateKind);
        Assert.Equal(RefuelerAbortReason.RefuelerEmpty, Assert.Single(emptyAbortCtx.RecordedEvents.OfType<RefuelerApproachAbortedEvent>()).Reason);

        // Approaching -> allied fleet missing from context -> TargetDestroyed abort.
        RefuelerUnit orphanFleetUnit = RefuelerUnit.CreateFull(RefuelerId.New(), fleetId, Vector2D.Create(10.0, 50.0).Value, fastConfig, clock).Value;
        RefuelerAutopilot orphanAutopilot = new(registryTwo, selector);
        Assert.True(orphanAutopilot.RegisterUnit(orphanFleetUnit).IsSuccess);
        orphanAutopilot.Advance(new StubTickPhaseContext(TickPhase.EnvironmentMovement, 18, Arena, [fleetTwo])); // -> Approaching
        StubTickPhaseContext missingFleetAbortCtx = new(TickPhase.EnvironmentMovement, 19, Arena, []);
        orphanAutopilot.Advance(missingFleetAbortCtx);
        Assert.Equal(RefuelerStateKind.Idle, orphanFleetUnit.StateKind);
        Assert.Equal(RefuelerAbortReason.TargetDestroyed, Assert.Single(missingFleetAbortCtx.RecordedEvents.OfType<RefuelerApproachAbortedEvent>()).Reason);

        // Approaching -> target tank unregistered from registry -> TargetNoLongerNeedsFuel abort.
        ShipFuelRegistry mutableRegistry = new();
        ShipId dynamicShipId = ShipId.New();
        FleetAggregate fleetThree = CreateMultiShipFleet(fleetId, PlayerId.New(), [(dynamicShipId, Vector2D.Create(80.0, 50.0).Value)], clock);
        ShipFuelTank dynamicTank = ShipFuelTank.Create(dynamicShipId, capacity: 20, initialBalance: 2, clock).Value;
        Assert.True(mutableRegistry.Register(dynamicTank).IsSuccess);
        ToggleableFuelRegistry proxyRegistry = new(mutableRegistry);
        RefuelerUnit unregUnit = RefuelerUnit.CreateFull(RefuelerId.New(), fleetId, Vector2D.Create(10.0, 50.0).Value, fastConfig, clock).Value;
        RefuelerAutopilot unregAutopilot = new(proxyRegistry, selector);
        Assert.True(unregAutopilot.RegisterUnit(unregUnit).IsSuccess);
        unregAutopilot.Advance(new StubTickPhaseContext(TickPhase.EnvironmentMovement, 20, Arena, [fleetThree])); // -> Approaching
        proxyRegistry.HideAll = true;
        StubTickPhaseContext unregAbortCtx = new(TickPhase.EnvironmentMovement, 21, Arena, [fleetThree]);
        unregAutopilot.Advance(unregAbortCtx);
        Assert.Equal(RefuelerStateKind.Idle, unregUnit.StateKind);
        Assert.Equal(RefuelerAbortReason.TargetNoLongerNeedsFuel, Assert.Single(unregAbortCtx.RecordedEvents.OfType<RefuelerApproachAbortedEvent>()).Reason);
    }

    [Fact]
    public void BattleSession_WithFuelAndRefuelerPlugins_ShouldCompleteFullRefuelingCycleAndResumeStrandedShip()
    {
        FixedTimeProvider clock = new(BaseTimestamp);

        FleetId fleetAId = FleetId.Parse("11111111-0000-0000-0000-000000000001");
        FleetId fleetBId = FleetId.Parse("22222222-0000-0000-0000-000000000002");
        PlayerId playerAId = PlayerId.Parse("aaaaaaaa-0000-0000-0000-000000000001");
        PlayerId playerBId = PlayerId.Parse("bbbbbbbb-0000-0000-0000-000000000002");
        ShipId shipAId = ShipId.Parse("cccccccc-0000-0000-0000-000000000001");
        ShipId shipBId = ShipId.Parse("dddddddd-0000-0000-0000-000000000002");

        ShipClass corvette = CreateShipClass(speed: 5.0, fuelCapacity: 10);
        FleetComposition compA = BuildComposition(fleetAId, playerAId, [(shipAId, corvette, Vector2D.Create(20.0, 50.0).Value, DiscreteAngle.Create(0).Value)]);
        FleetComposition compB = BuildComposition(fleetBId, playerBId, [(shipBId, corvette, Vector2D.Create(180.0, 50.0).Value, DiscreteAngle.Create(4).Value)]);

        ShipFuelRegistry fuelRegistry = new();
        // Ship A starts with only 2 fuel (enough for 1 move, then stranded at x=25 with 0 fuel!).
        ShipFuelTank tankA = ShipFuelTank.Create(shipAId, capacity: 10, initialBalance: 2, clock).Value;
        ShipFuelTank tankB = ShipFuelTank.CreateFull(shipBId, capacity: 10, clock).Value;
        Assert.True(fuelRegistry.Register(tankA).IsSuccess);
        Assert.True(fuelRegistry.Register(tankB).IsSuccess);

        FuelRulePlugin fuelPlugin = FuelRulePlugin.Create(fuelRegistry, FuelConsumptionConfig.Standard).Value;

        RefuelerConfig refuelerConfig = RefuelerConfig.Create(
            fuelCapacity: 30,
            dockingRadius: 6.0,
            speed: 5.0,
            transferPortion: 6,
            lowFuelThresholdRatio: 0.5,
            maxApproachTicks: 4,
            cooldownTicks: 2).Value;
        RefuelerId refuelerId = RefuelerId.Parse("eeeeeeee-0000-0000-0000-000000000001");
        RefuelerUnit refueler = RefuelerUnit.CreateFull(refuelerId, fleetAId, Vector2D.Create(15.0, 50.0).Value, refuelerConfig, clock).Value;
        RefuelerAutopilot autopilot = new(fuelRegistry, new LowestFuelTargetSelector());
        Assert.True(autopilot.RegisterUnit(refueler).IsSuccess);
        RefuelerRulePlugin refuelerPlugin = RefuelerRulePlugin.Create(autopilot).Value;

        RuleBusBuilder busBuilder = new(clock);
        _ = busBuilder.AddPlugin(fuelPlugin).AddPlugin(refuelerPlugin);
        RuleBus ruleBus = busBuilder.Build().Value;

        BattleSessionConfig sessionConfig = BattleSessionConfig.Create(
            SessionId.Parse("ffffffff-0000-0000-0000-000000000001"),
            SeasonId.Create("season-2026"),
            Arena,
            maxTicks: 20,
            seed: 42,
            isRated: true).Value;

        // Bot A tries to move straight every tick.
        BattleSession session = BattleSession.Create(
            sessionConfig,
            new BattleFleetParticipant(compA, new AlwaysMoveBot(shipAId)),
            new BattleFleetParticipant(compB, new IdleBot()),
            CreateWeaponCatalog(clock),
            clock,
            new BattleSessionPolicies { RulePipeline = ruleBus });

        // Tick 1: Ship A moves 20 -> 25 (fuel 2 -> 0); refueler at x=15 acquires Ship A (dist = 10 > 6) -> Approaching.
        TickExecutionReport t1 = session.StepTick().Value;
        Assert.Equal(Vector2D.Create(25.0, 50.0).Value, GetShipPosition(t1, shipAId));
        Assert.Equal(0, tankA.Balance);
        Assert.Equal(RefuelerStateKind.Approaching, refueler.StateKind);
        Assert.Single(t1.TickEvents.OfType<RefuelerTargetAcquiredEvent>());

        // Tick 2: Ship A blocked by empty fuel (stays at x=25); refueler moves 15 -> 20 (dist = 5 <= 6) -> Docking.
        TickExecutionReport t2 = session.StepTick().Value;
        Assert.Equal(Vector2D.Create(25.0, 50.0).Value, GetShipPosition(t2, shipAId));
        Assert.Single(t2.TickEvents.OfType<MoveBlockedByFuelEvent>());
        Assert.Equal(RefuelerStateKind.Docking, refueler.StateKind);
        Assert.Single(t2.TickEvents.OfType<RefuelerMovedEvent>());

        // Tick 3: Ship A still at x=25; refueler station-keeps (20 -> 25, dist = 0 <= 6) and docks -> Transferring.
        TickExecutionReport t3 = session.StepTick().Value;
        Assert.Equal(RefuelerStateKind.Transferring, refueler.StateKind);
        RefuelerDockedEvent docked = Assert.Single(t3.TickEvents.OfType<RefuelerDockedEvent>());
        Assert.Equal(shipAId, docked.TargetShipId);
        Assert.Equal(0.0, docked.DistanceToTarget, 10);

        // Tick 4: Refueler transfers 6 fuel to Ship A (0 -> 6, refueler 30 -> 24) -> Cooldown (2 ticks).
        TickExecutionReport t4 = session.StepTick().Value;
        Assert.Equal(RefuelerStateKind.Cooldown, refueler.StateKind);
        Assert.Equal(6, tankA.Balance);
        Assert.Equal(24, refueler.FuelReserve);
        RefuelerFuelTransferredEvent transferred = Assert.Single(t4.TickEvents.OfType<RefuelerFuelTransferredEvent>());
        Assert.Equal(6, transferred.TransferredAmount);
        Assert.Single(t4.TickEvents.OfType<FuelRefilledEvent>());

        // Tick 5: Ship A RESUMES MOVING (25 -> 30, fuel 6 -> 4)! Refueler ticks cooldown (2 -> 1).
        TickExecutionReport t5 = session.StepTick().Value;
        Assert.Equal(Vector2D.Create(30.0, 50.0).Value, GetShipPosition(t5, shipAId));
        Assert.Equal(4, tankA.Balance);
        Assert.Equal(RefuelerStateKind.Cooldown, refueler.StateKind);
        Assert.Equal(1, refueler.CooldownRemainingTicks);

        // Tick 6: Refueler finishes cooldown (1 -> 0) -> Idle!
        TickExecutionReport t6 = session.StepTick().Value;
        Assert.Equal(RefuelerStateKind.Idle, refueler.StateKind);

        RefuelingServiceMonitor monitor = refuelerPlugin.CaptureMonitor(t6.TickNumber);
        Assert.Equal(6, monitor.TickNumber);
        Assert.Equal(24, monitor.TotalFuelReserve);
        Assert.Equal(6, monitor.TotalFuelTransferred);
        Assert.Equal(1, monitor.TotalCompletedTransfers);
        Assert.Equal(0, monitor.TotalAbortedAttempts);
        Assert.True(monitor.TryGetRefueler(refuelerId, out RefuelerTelemetry? refTelemetry));
        Assert.Equal(RefuelerStateKind.Idle, refTelemetry.State);
    }

    [Fact]
    public void BattleSession_WithRefuelerPlugin_ShouldBreakEvadingTargetDeadlockAndSwitchToSecondAlly()
    {
        FixedTimeProvider clock = new(BaseTimestamp);

        FleetId fleetAId = FleetId.Parse("11111111-0000-0000-0000-000000000001");
        FleetId fleetBId = FleetId.Parse("22222222-0000-0000-0000-000000000002");
        PlayerId playerAId = PlayerId.Parse("aaaaaaaa-0000-0000-0000-000000000001");
        PlayerId playerBId = PlayerId.Parse("bbbbbbbb-0000-0000-0000-000000000002");
        ShipId evaderId = ShipId.Parse("cccccccc-0000-0000-0000-000000000001");
        ShipId stationaryAllyId = ShipId.Parse("cccccccc-0000-0000-0000-000000000002");
        ShipId enemyId = ShipId.Parse("dddddddd-0000-0000-0000-000000000002");

        // Fast evader (speed 10 > refueler speed 5) flees east every tick; stationary ally stays at (20, 50).
        ShipClass interceptor = CreateShipClass(speed: 10.0, fuelCapacity: 20, id: "interceptor");
        ShipClass frigate = CreateShipClass(speed: 4.0, fuelCapacity: 20, id: "frigate");

        FleetComposition compA = BuildComposition(
            fleetAId,
            playerAId,
            [
                (evaderId, interceptor, Vector2D.Create(30.0, 50.0).Value, DiscreteAngle.Create(0).Value),
                (stationaryAllyId, frigate, Vector2D.Create(20.0, 50.0).Value, DiscreteAngle.Create(0).Value),
            ]);
        FleetComposition compB = BuildComposition(
            fleetBId,
            playerBId,
            [(enemyId, frigate, Vector2D.Create(180.0, 180.0).Value, DiscreteAngle.Create(4).Value)]);

        ShipFuelRegistry fuelRegistry = new();
        // Evader has LOWER fuel ratio (4/20 = 20%) than stationary ally (8/20 = 40%), so selector picks evader first!
        ShipFuelTank evaderTank = ShipFuelTank.Create(evaderId, capacity: 20, initialBalance: 4, clock).Value;
        ShipFuelTank allyTank = ShipFuelTank.Create(stationaryAllyId, capacity: 20, initialBalance: 8, clock).Value;
        ShipFuelTank enemyTank = ShipFuelTank.CreateFull(enemyId, capacity: 20, clock).Value;
        Assert.True(fuelRegistry.Register(evaderTank).IsSuccess);
        Assert.True(fuelRegistry.Register(allyTank).IsSuccess);
        Assert.True(fuelRegistry.Register(enemyTank).IsSuccess);

        // Move costs 1 fuel so evader can flee for 4 ticks before running dry, proving no mutual lock during pursuit.
        FuelConsumptionConfig fuelConfig = FuelConsumptionConfig.Create(moveCost: 1, rotateCostPerStep: 1).Value;
        FuelRulePlugin fuelPlugin = FuelRulePlugin.Create(fuelRegistry, fuelConfig).Value;

        RefuelerConfig refuelerConfig = RefuelerConfig.Create(
            fuelCapacity: 40,
            dockingRadius: 8.0,
            speed: 5.0,
            transferPortion: 10,
            lowFuelThresholdRatio: 0.5,
            maxApproachTicks: 2,
            cooldownTicks: 3).Value;
        RefuelerUnit refueler = RefuelerUnit.CreateFull(
            RefuelerId.New(), fleetAId, Vector2D.Create(18.0, 50.0).Value, refuelerConfig, clock).Value;
        RefuelerAutopilot autopilot = new(fuelRegistry, new LowestFuelTargetSelector());
        Assert.True(autopilot.RegisterUnit(refueler).IsSuccess);
        RefuelerRulePlugin refuelerPlugin = RefuelerRulePlugin.Create(autopilot).Value;

        RuleBusBuilder busBuilder = new(clock);
        _ = busBuilder.AddPlugin(fuelPlugin).AddPlugin(refuelerPlugin);
        RuleBus ruleBus = busBuilder.Build().Value;

        BattleSessionConfig sessionConfig = BattleSessionConfig.Create(
            SessionId.Parse("ffffffff-0000-0000-0000-000000000002"),
            SeasonId.Create("season-2026"),
            Arena,
            maxTicks: 20,
            seed: 77,
            isRated: true).Value;

        BattleSession session = BattleSession.Create(
            sessionConfig,
            new BattleFleetParticipant(compA, new AlwaysMoveBot(evaderId)),
            new BattleFleetParticipant(compB, new IdleBot()),
            CreateWeaponCatalog(clock),
            clock,
            new BattleSessionPolicies { RulePipeline = ruleBus });

        List<IDomainEvent> allEvents = [];
        for (int tick = 1; tick <= 9; tick++)
        {
            TickExecutionReport report = session.StepTick().Value;
            allEvents.AddRange(report.TickEvents);
        }

        // 1) Evader was never blocked by the refueler while it had fuel (moved 4 times: 30 -> 70).
        ShipTelemetry evaderEnd = session.CaptureRadarSnapshot().Fleets
            .SelectMany(static f => f.Ships)
            .Single(s => s.Id == evaderId);
        Assert.Equal(Vector2D.Create(70.0, 50.0).Value, evaderEnd.Position);

        // 2) HS-8 triggered ApproachTimeout against evader, preventing infinite pursuit deadlock.
        RefuelerApproachAbortedEvent abort = Assert.Single(allEvents.OfType<RefuelerApproachAbortedEvent>());
        Assert.Equal(evaderId, abort.TargetShipId);
        Assert.Equal(RefuelerAbortReason.ApproachTimeout, abort.Reason);
        Assert.Equal(2, abort.ApproachTicksElapsed);

        // 3) After cooldown, refueler switched to stationaryAllyId and successfully refueled it (8 -> 18)!
        Assert.Equal(18, allyTank.Balance);
        RefuelerFuelTransferredEvent allyTransfer = Assert.Single(allEvents.OfType<RefuelerFuelTransferredEvent>());
        Assert.Equal(stationaryAllyId, allyTransfer.TargetShipId);
        Assert.Equal(10, allyTransfer.TransferredAmount);

        RefuelingServiceMonitor monitor = refuelerPlugin.CaptureMonitor(9);
        Assert.Equal(1, monitor.TotalAbortedAttempts);
        Assert.Equal(1, monitor.TotalCompletedTransfers);
        Assert.Equal(10, monitor.TotalFuelTransferred);
    }

    [Fact]
    public void CandidatesTelemetryMonitorAndEvents_ShouldValidateInvariantsNormalizeUtcAndRoundTripJson()
    {
        JsonSerializerOptions strictOptions = new()
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
        };

        RefuelerId refLow = RefuelerId.Parse("11111111-0000-0000-0000-000000000001");
        RefuelerId refHigh = RefuelerId.Parse("22222222-0000-0000-0000-000000000002");
        SessionId sessionId = SessionId.New();
        FleetId fleetId = FleetId.New();
        ShipId shipId = ShipId.New();
        Vector2D pos = Vector2D.Create(15.0, 25.0).Value;
        Vector2D nextPos = Vector2D.Create(20.0, 25.0).Value;
        DateTimeOffset nonUtc = new(2026, 12, 17, 15, 0, 0, TimeSpan.FromHours(3));
        DateTimeOffset expectedUtc = nonUtc.ToUniversalTime();

        // 1) RefuelingTargetCandidate validation + JSON round-trip.
        Assert.Throws<ArgumentException>(() => new RefuelingTargetCandidate(default, fleetId, pos, 5, 10, 4.0));
        Assert.Throws<ArgumentException>(() => new RefuelingTargetCandidate(shipId, default, pos, 5, 10, 4.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RefuelingTargetCandidate(shipId, fleetId, pos, 0, 0, 4.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RefuelingTargetCandidate(shipId, fleetId, pos, -1, 10, 4.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RefuelingTargetCandidate(shipId, fleetId, pos, 11, 10, 4.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RefuelingTargetCandidate(shipId, fleetId, pos, 5, 10, -1.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RefuelingTargetCandidate(shipId, fleetId, pos, 5, 10, double.NaN));

        RefuelingTargetCandidate candidate = new(shipId, fleetId, pos, 0, 10, 0.0);
        Assert.Equal(candidate, JsonSerializer.Deserialize<RefuelingTargetCandidate>(
            JsonSerializer.Serialize(candidate, strictOptions), strictOptions));

        // 2) RefuelerTelemetry validation + JSON round-trip.
        Assert.Throws<ArgumentException>(() => new RefuelerTelemetry(default, fleetId, pos, 10, 20, RefuelerStateKind.Idle, null, 0, 0, 0, 0, 0));
        Assert.Throws<ArgumentException>(() => new RefuelerTelemetry(refLow, default, pos, 10, 20, RefuelerStateKind.Idle, null, 0, 0, 0, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RefuelerTelemetry(refLow, fleetId, pos, 0, 0, RefuelerStateKind.Idle, null, 0, 0, 0, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RefuelerTelemetry(refLow, fleetId, pos, -1, 20, RefuelerStateKind.Idle, null, 0, 0, 0, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RefuelerTelemetry(refLow, fleetId, pos, 21, 20, RefuelerStateKind.Idle, null, 0, 0, 0, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RefuelerTelemetry(refLow, fleetId, pos, 10, 20, (RefuelerStateKind)99, null, 0, 0, 0, 0, 0));
        Assert.Throws<ArgumentException>(() => new RefuelerTelemetry(refLow, fleetId, pos, 10, 20, RefuelerStateKind.Approaching, default(ShipId), 0, 0, 0, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RefuelerTelemetry(refLow, fleetId, pos, 10, 20, RefuelerStateKind.Idle, null, -1, 0, 0, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RefuelerTelemetry(refLow, fleetId, pos, 10, 20, RefuelerStateKind.Idle, null, 0, -1, 0, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RefuelerTelemetry(refLow, fleetId, pos, 10, 20, RefuelerStateKind.Idle, null, 0, 0, -1, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RefuelerTelemetry(refLow, fleetId, pos, 10, 20, RefuelerStateKind.Idle, null, 0, 0, 0, -1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RefuelerTelemetry(refLow, fleetId, pos, 10, 20, RefuelerStateKind.Idle, null, 0, 0, 0, 0, -1));

        RefuelerTelemetry telLow = new(refLow, fleetId, pos, 0, 20, RefuelerStateKind.Idle, null, 0, 0, 0, 0, 0);
        RefuelerTelemetry telHigh = new(refHigh, fleetId, nextPos, 15, 20, RefuelerStateKind.Approaching, shipId, 1, 0, 5, 1, 2);
        Assert.Equal(telLow, JsonSerializer.Deserialize<RefuelerTelemetry>(JsonSerializer.Serialize(telLow, strictOptions), strictOptions));
        Assert.Equal(telHigh, JsonSerializer.Deserialize<RefuelerTelemetry>(JsonSerializer.Serialize(telHigh, strictOptions), strictOptions));

        // 3) RefuelingServiceMonitor capture guards + JSON round-trip + invalid JSON guards.
        Assert.Throws<ArgumentNullException>(() => RefuelingServiceMonitor.Capture(null!, 0));
        FixedTimeProvider clock = new(expectedUtc);
        RefuelerAutopilot autopilot = new(new ShipFuelRegistry(), new LowestFuelTargetSelector());
        Assert.Throws<ArgumentOutOfRangeException>(() => autopilot.CaptureMonitor(-1));
        Assert.True(autopilot.RegisterUnit(RefuelerUnit.CreateFull(refHigh, fleetId, nextPos, RefuelerConfig.Standard, clock).Value).IsSuccess);
        Assert.True(autopilot.RegisterUnit(RefuelerUnit.CreateFull(refLow, fleetId, pos, RefuelerConfig.Standard, clock).Value).IsSuccess);

        RefuelingServiceMonitor monitor = autopilot.CaptureMonitor(3);
        RefuelingServiceMonitor? restoredMonitor = JsonSerializer.Deserialize<RefuelingServiceMonitor>(
            JsonSerializer.Serialize(monitor, strictOptions), strictOptions);
        Assert.NotNull(restoredMonitor);
        Assert.Equal(3, restoredMonitor.TickNumber);
        Assert.Equal(monitor.Refuelers, restoredMonitor.Refuelers);
        Assert.Equal(80, restoredMonitor.TotalFuelReserve);
        Assert.True(restoredMonitor.TryGetRefueler(refLow, out _));
        Assert.False(restoredMonitor.TryGetRefueler(RefuelerId.New(), out _));

        // Unsorted JSON payload is canonically sorted upon restore.
        string unsortedMonitorJson = $"{{\"TickNumber\":2,\"Refuelers\":[{JsonSerializer.Serialize(telHigh)},{JsonSerializer.Serialize(telLow)}]}}";
        RefuelingServiceMonitor? sortedMonitor = JsonSerializer.Deserialize<RefuelingServiceMonitor>(unsortedMonitorJson);
        Assert.NotNull(sortedMonitor);
        Assert.Equal([refLow, refHigh], sortedMonitor.Refuelers.Select(static r => r.RefuelerId).ToArray());

        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<RefuelingServiceMonitor>("{\"TickNumber\":-1,\"Refuelers\":[]}"));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<RefuelingServiceMonitor>("{\"TickNumber\":1,\"Refuelers\":null}"));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<RefuelingServiceMonitor>("{\"TickNumber\":1,\"Refuelers\":[null]}"));
        string duplicateMonitorJson = $"{{\"TickNumber\":1,\"Refuelers\":[{JsonSerializer.Serialize(telLow)},{JsonSerializer.Serialize(telLow)}]}}";
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<RefuelingServiceMonitor>(duplicateMonitorJson));

        // 4) RefuelerTargetAcquiredEvent validation + UTC normalization + JSON round-trip.
        Guid eventId = Guid.NewGuid();
        Assert.Throws<ArgumentException>(() => new RefuelerTargetAcquiredEvent(Guid.Empty, nonUtc, sessionId, 1, refLow, fleetId, shipId, 5.0));
        Assert.Throws<ArgumentException>(() => new RefuelerTargetAcquiredEvent(eventId, default, sessionId, 1, refLow, fleetId, shipId, 5.0));
        Assert.Throws<ArgumentException>(() => new RefuelerTargetAcquiredEvent(eventId, nonUtc, default, 1, refLow, fleetId, shipId, 5.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RefuelerTargetAcquiredEvent(eventId, nonUtc, sessionId, -1, refLow, fleetId, shipId, 5.0));
        Assert.Throws<ArgumentException>(() => new RefuelerTargetAcquiredEvent(eventId, nonUtc, sessionId, 1, default, fleetId, shipId, 5.0));
        Assert.Throws<ArgumentException>(() => new RefuelerTargetAcquiredEvent(eventId, nonUtc, sessionId, 1, refLow, default, shipId, 5.0));
        Assert.Throws<ArgumentException>(() => new RefuelerTargetAcquiredEvent(eventId, nonUtc, sessionId, 1, refLow, fleetId, default, 5.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RefuelerTargetAcquiredEvent(eventId, nonUtc, sessionId, 1, refLow, fleetId, shipId, -1.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RefuelerTargetAcquiredEvent(eventId, nonUtc, sessionId, 1, refLow, fleetId, shipId, double.NaN));

        RefuelerTargetAcquiredEvent acquiredEvent = new(eventId, nonUtc, sessionId, 0, refLow, fleetId, shipId, 0.0);
        Assert.Equal(expectedUtc, acquiredEvent.OccurredAtUtc);
        Assert.Equal(acquiredEvent, JsonSerializer.Deserialize<RefuelerTargetAcquiredEvent>(
            JsonSerializer.Serialize(acquiredEvent, strictOptions), strictOptions));

        // 5) RefuelerMovedEvent validation + UTC normalization + JSON round-trip.
        Assert.Throws<ArgumentException>(() => new RefuelerMovedEvent(Guid.Empty, nonUtc, refLow, fleetId, pos, nextPos));
        Assert.Throws<ArgumentException>(() => new RefuelerMovedEvent(eventId, default, refLow, fleetId, pos, nextPos));
        Assert.Throws<ArgumentException>(() => new RefuelerMovedEvent(eventId, nonUtc, default, fleetId, pos, nextPos));
        Assert.Throws<ArgumentException>(() => new RefuelerMovedEvent(eventId, nonUtc, refLow, default, pos, nextPos));

        RefuelerMovedEvent movedEvent = new(eventId, nonUtc, refLow, fleetId, pos, nextPos);
        Assert.Equal(expectedUtc, movedEvent.OccurredAtUtc);
        Assert.Equal(movedEvent, JsonSerializer.Deserialize<RefuelerMovedEvent>(
            JsonSerializer.Serialize(movedEvent, strictOptions), strictOptions));

        // 6) RefuelerDockedEvent validation + UTC normalization + JSON round-trip.
        Assert.Throws<ArgumentException>(() => new RefuelerDockedEvent(Guid.Empty, nonUtc, sessionId, 1, refLow, fleetId, shipId, 4.0, 8.0));
        Assert.Throws<ArgumentException>(() => new RefuelerDockedEvent(eventId, default, sessionId, 1, refLow, fleetId, shipId, 4.0, 8.0));
        Assert.Throws<ArgumentException>(() => new RefuelerDockedEvent(eventId, nonUtc, default, 1, refLow, fleetId, shipId, 4.0, 8.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RefuelerDockedEvent(eventId, nonUtc, sessionId, -1, refLow, fleetId, shipId, 4.0, 8.0));
        Assert.Throws<ArgumentException>(() => new RefuelerDockedEvent(eventId, nonUtc, sessionId, 1, default, fleetId, shipId, 4.0, 8.0));
        Assert.Throws<ArgumentException>(() => new RefuelerDockedEvent(eventId, nonUtc, sessionId, 1, refLow, default, shipId, 4.0, 8.0));
        Assert.Throws<ArgumentException>(() => new RefuelerDockedEvent(eventId, nonUtc, sessionId, 1, refLow, fleetId, default, 4.0, 8.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RefuelerDockedEvent(eventId, nonUtc, sessionId, 1, refLow, fleetId, shipId, 0.0, 0.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RefuelerDockedEvent(eventId, nonUtc, sessionId, 1, refLow, fleetId, shipId, 0.0, double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RefuelerDockedEvent(eventId, nonUtc, sessionId, 1, refLow, fleetId, shipId, -0.1, 8.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RefuelerDockedEvent(eventId, nonUtc, sessionId, 1, refLow, fleetId, shipId, 8.1, 8.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RefuelerDockedEvent(eventId, nonUtc, sessionId, 1, refLow, fleetId, shipId, double.NaN, 8.0));

        RefuelerDockedEvent dockedEvent = new(eventId, nonUtc, sessionId, 0, refLow, fleetId, shipId, 0.0, 8.0);
        Assert.Equal(expectedUtc, dockedEvent.OccurredAtUtc);
        Assert.Equal(dockedEvent, JsonSerializer.Deserialize<RefuelerDockedEvent>(
            JsonSerializer.Serialize(dockedEvent, strictOptions), strictOptions));

        // 7) RefuelerFuelTransferredEvent validation + UTC normalization + JSON round-trip.
        Assert.Throws<ArgumentException>(() => new RefuelerFuelTransferredEvent(Guid.Empty, nonUtc, sessionId, 1, refLow, fleetId, shipId, 5, 10, 15, 20, 2.0));
        Assert.Throws<ArgumentException>(() => new RefuelerFuelTransferredEvent(eventId, default, sessionId, 1, refLow, fleetId, shipId, 5, 10, 15, 20, 2.0));
        Assert.Throws<ArgumentException>(() => new RefuelerFuelTransferredEvent(eventId, nonUtc, default, 1, refLow, fleetId, shipId, 5, 10, 15, 20, 2.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RefuelerFuelTransferredEvent(eventId, nonUtc, sessionId, -1, refLow, fleetId, shipId, 5, 10, 15, 20, 2.0));
        Assert.Throws<ArgumentException>(() => new RefuelerFuelTransferredEvent(eventId, nonUtc, sessionId, 1, default, fleetId, shipId, 5, 10, 15, 20, 2.0));
        Assert.Throws<ArgumentException>(() => new RefuelerFuelTransferredEvent(eventId, nonUtc, sessionId, 1, refLow, default, shipId, 5, 10, 15, 20, 2.0));
        Assert.Throws<ArgumentException>(() => new RefuelerFuelTransferredEvent(eventId, nonUtc, sessionId, 1, refLow, fleetId, default, 5, 10, 15, 20, 2.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RefuelerFuelTransferredEvent(eventId, nonUtc, sessionId, 1, refLow, fleetId, shipId, 0, 10, 15, 20, 2.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RefuelerFuelTransferredEvent(eventId, nonUtc, sessionId, 1, refLow, fleetId, shipId, 5, -1, 15, 20, 2.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RefuelerFuelTransferredEvent(eventId, nonUtc, sessionId, 1, refLow, fleetId, shipId, 5, 10, 0, 0, 2.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RefuelerFuelTransferredEvent(eventId, nonUtc, sessionId, 1, refLow, fleetId, shipId, 5, 10, -1, 20, 2.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RefuelerFuelTransferredEvent(eventId, nonUtc, sessionId, 1, refLow, fleetId, shipId, 5, 10, 21, 20, 2.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RefuelerFuelTransferredEvent(eventId, nonUtc, sessionId, 1, refLow, fleetId, shipId, 5, 10, 15, 20, -0.5));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RefuelerFuelTransferredEvent(eventId, nonUtc, sessionId, 1, refLow, fleetId, shipId, 5, 10, 15, 20, double.PositiveInfinity));

        RefuelerFuelTransferredEvent transferredEvent = new(eventId, nonUtc, sessionId, 0, refLow, fleetId, shipId, 5, 0, 5, 20, 0.0);
        Assert.Equal(expectedUtc, transferredEvent.OccurredAtUtc);
        Assert.Equal(transferredEvent, JsonSerializer.Deserialize<RefuelerFuelTransferredEvent>(
            JsonSerializer.Serialize(transferredEvent, strictOptions), strictOptions));

        // 8) RefuelerApproachAbortedEvent validation + UTC normalization + JSON round-trip.
        Assert.Throws<ArgumentException>(() => new RefuelerApproachAbortedEvent(Guid.Empty, nonUtc, sessionId, 1, refLow, fleetId, shipId, RefuelerAbortReason.ApproachTimeout, 2));
        Assert.Throws<ArgumentException>(() => new RefuelerApproachAbortedEvent(eventId, default, sessionId, 1, refLow, fleetId, shipId, RefuelerAbortReason.ApproachTimeout, 2));
        Assert.Throws<ArgumentException>(() => new RefuelerApproachAbortedEvent(eventId, nonUtc, default, 1, refLow, fleetId, shipId, RefuelerAbortReason.ApproachTimeout, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RefuelerApproachAbortedEvent(eventId, nonUtc, sessionId, -1, refLow, fleetId, shipId, RefuelerAbortReason.ApproachTimeout, 2));
        Assert.Throws<ArgumentException>(() => new RefuelerApproachAbortedEvent(eventId, nonUtc, sessionId, 1, default, fleetId, shipId, RefuelerAbortReason.ApproachTimeout, 2));
        Assert.Throws<ArgumentException>(() => new RefuelerApproachAbortedEvent(eventId, nonUtc, sessionId, 1, refLow, default, shipId, RefuelerAbortReason.ApproachTimeout, 2));
        Assert.Throws<ArgumentException>(() => new RefuelerApproachAbortedEvent(eventId, nonUtc, sessionId, 1, refLow, fleetId, default, RefuelerAbortReason.ApproachTimeout, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RefuelerApproachAbortedEvent(eventId, nonUtc, sessionId, 1, refLow, fleetId, shipId, (RefuelerAbortReason)99, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RefuelerApproachAbortedEvent(eventId, nonUtc, sessionId, 1, refLow, fleetId, shipId, RefuelerAbortReason.ApproachTimeout, -1));

        RefuelerApproachAbortedEvent abortedEvent = new(eventId, nonUtc, sessionId, 0, refLow, fleetId, shipId, RefuelerAbortReason.OutOfRange, 0);
        Assert.Equal(expectedUtc, abortedEvent.OccurredAtUtc);
        Assert.Equal(abortedEvent, JsonSerializer.Deserialize<RefuelerApproachAbortedEvent>(
            JsonSerializer.Serialize(abortedEvent, strictOptions), strictOptions));
    }

    private static Vector2D GetShipPosition(TickExecutionReport report, ShipId shipId)
    {
        return report.RadarSnapshot.Fleets
            .SelectMany(static f => f.Ships)
            .Single(s => s.Id == shipId)
            .Position;
    }

    private static ShipClass CreateShipClass(double speed, int fuelCapacity, string id = "corvette")
    {
        ShipClass draft = ShipClass.Create(
            ShipClassId.Create(id),
            id,
            maxHull: 100,
            maxShield: 50,
            speed: speed,
            hitboxRadius: 2.0,
            baseFuelCapacity: fuelCapacity,
            baseAmmoCapacity: 5).Value;
        return draft.Publish().Value;
    }

    private static FleetComposition BuildComposition(
        FleetId fleetId,
        PlayerId playerId,
        (ShipId ShipId, ShipClass ShipClass, Vector2D Position, DiscreteAngle Heading)[] ships)
    {
        FleetCompositionBuilder builder = new();
        _ = builder.ForFleet(fleetId, playerId).WithinBounds(Arena);
        for (int i = 0; i < ships.Length; i++)
        {
            _ = builder.AddShip(ships[i].ShipId, ships[i].ShipClass, ships[i].Position, ships[i].Heading);
        }

        return builder.Build().Value;
    }

    private static FleetAggregate CreateMultiShipFleet(
        FleetId fleetId,
        PlayerId playerId,
        (ShipId ShipId, Vector2D Position)[] placements,
        TimeProvider clock)
    {
        ShipClass corvette = CreateShipClass(speed: 10.0, fuelCapacity: 20);
        FleetCompositionBuilder builder = new();
        _ = builder.ForFleet(fleetId, playerId).WithinBounds(Arena);
        for (int i = 0; i < placements.Length; i++)
        {
            _ = builder.AddShip(placements[i].ShipId, corvette, placements[i].Position, DiscreteAngle.Create(0).Value);
        }

        return builder.Build().Value.CreateFleet(clock);
    }

    private static WeaponCatalog CreateWeaponCatalog(TimeProvider clock)
    {
        WeaponCatalog catalog = new(clock);
        WeaponType torpedo = WeaponType.Create(
            WeaponTypeId.Create("torpedo"),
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

    private sealed class AlwaysMoveBot(ShipId shipId) : IBotCommandSource
    {
        public IReadOnlyList<IBattleCommand> GetCommands(BotDecisionContext context)
        {
            return [MoveShipCommand.Create(shipId).Value];
        }
    }

    private sealed class ToggleableFuelRegistry(ShipFuelRegistry inner) : IShipFuelRegistry
    {
        public bool HideAll { get; set; }

        public DomainResult Register(ShipFuelTank tank)
        {
            return inner.Register(tank);
        }

        public bool TryGet(ShipId shipId, [NotNullWhen(true)] out ShipFuelTank? tank)
        {
            if (HideAll)
            {
                tank = null;
                return false;
            }

            return inner.TryGet(shipId, out tank);
        }

        public IReadOnlyList<ShipFuelTank> GetAll()
        {
            return HideAll ? [] : inner.GetAll();
        }
    }

    [Fact]
    public void RefuelerAutopilot_ShouldStationKeepReserveTargetsAcrossTankersAndResupplyAmmo()
    {
        FixedTimeProvider clock = new(BaseTimestamp);
        FleetId fleetId = FleetId.New();
        ShipId shipAId = ShipId.Parse("11111111-0000-0000-0000-000000000001");
        ShipId shipBId = ShipId.Parse("11111111-0000-0000-0000-000000000002");

        ShipFuelRegistry fuelRegistry = new();
        ShipFuelTank tankA = ShipFuelTank.Create(shipAId, capacity: 40, initialBalance: 5, clock).Value;
        ShipFuelTank tankB = ShipFuelTank.Create(shipBId, capacity: 40, initialBalance: 6, clock).Value;
        Assert.True(fuelRegistry.Register(tankA).IsSuccess);
        Assert.True(fuelRegistry.Register(tankB).IsSuccess);

        ShipAmmoRegistry ammoRegistry = new();
        ShipAmmoBay bayA = ShipAmmoBay.Create(shipAId, capacity: 10, initialCount: 2, clock).Value;
        Assert.True(ammoRegistry.Register(bayA).IsSuccess);
        // Deliberately leave shipB without an ammo bay to verify safe TryResupplyTargetAmmo miss path.

        LowestFuelTargetSelector selector = new();
        Assert.Throws<ArgumentOutOfRangeException>(() => new RefuelerAutopilot(fuelRegistry, selector, ammoRegistry, ammoResupplyPerTransfer: -1));

        // DockingRadius = 10, Speed = 2.5 -> distance = 8.0 is > 0.5 * 10 (5.0) and <= 10.0 so station-keeping runs!
        RefuelerConfig cfg = RefuelerConfig.Create(
            fuelCapacity: 100,
            dockingRadius: 10.0,
            speed: 2.5,
            transferPortion: 20,
            lowFuelThresholdRatio: 0.5,
            maxApproachTicks: 5,
            cooldownTicks: 2).Value;

        RefuelerUnit tanker1 = RefuelerUnit.CreateFull(
            RefuelerId.Parse("aaaaaaaa-0000-0000-0000-000000000001"),
            fleetId,
            Vector2D.Create(12.0, 50.0).Value,
            cfg,
            clock).Value;
        RefuelerUnit tanker2 = RefuelerUnit.CreateFull(
            RefuelerId.Parse("aaaaaaaa-0000-0000-0000-000000000002"),
            fleetId,
            Vector2D.Create(62.0, 50.0).Value,
            cfg,
            clock).Value;

        RefuelerAutopilot autopilot = new(fuelRegistry, selector, ammoRegistry, ammoResupplyPerTransfer: 4);
        Assert.Same(ammoRegistry, autopilot.AmmoRegistry);
        Assert.Equal(4, autopilot.AmmoResupplyPerTransfer);
        Assert.True(autopilot.RegisterUnit(tanker1).IsSuccess);
        Assert.True(autopilot.RegisterUnit(tanker2).IsSuccess);

        FleetAggregate fleet = CreateMultiShipFleet(
            fleetId,
            PlayerId.New(),
            [
                (shipAId, Vector2D.Create(20.0, 50.0).Value),
                (shipBId, Vector2D.Create(70.0, 50.0).Value),
            ],
            clock);

        // Tick 1: tanker1 claims shipA (reserved!), tanker2 skips shipA and claims shipB! Both enter Docking (dist = 8 <= 10).
        autopilot.Advance(new StubTickPhaseContext(TickPhase.EnvironmentMovement, 1, Arena, [fleet]));
        Assert.Equal(shipAId, tanker1.CurrentTargetShipId);
        Assert.Equal(shipBId, tanker2.CurrentTargetShipId);
        Assert.Equal(RefuelerStateKind.Docking, tanker1.StateKind);
        Assert.Equal(RefuelerStateKind.Docking, tanker2.StateKind);

        // Tick 2: Docking station-keeps closer (x: 12 -> 14.5, dist becomes 5.5 > 5.0) and transitions to Transferring.
        autopilot.Advance(new StubTickPhaseContext(TickPhase.EnvironmentMovement, 2, Arena, [fleet]));
        Assert.Equal(RefuelerStateKind.Transferring, tanker1.StateKind);
        Assert.Equal(RefuelerStateKind.Transferring, tanker2.StateKind);
        Assert.True(tanker1.Position.X > 12.0);

        // Tick 3: Transferring station-keeps again (dist 5.5 > 5.0 -> moves to 17.0), transfers fuel, and refills shipA's ammo!
        autopilot.Advance(new StubTickPhaseContext(TickPhase.EnvironmentMovement, 3, Arena, [fleet]));
        Assert.Equal(RefuelerStateKind.Cooldown, tanker1.StateKind);
        Assert.Equal(RefuelerStateKind.Cooldown, tanker2.StateKind);
        Assert.True(tanker1.Position.X > 14.5);
        Assert.Equal(25, tankA.Balance);
        Assert.Equal(26, tankB.Balance);
        Assert.Equal(6, bayA.Count);
    }

    private sealed class StubTickPhaseContext : ITickPhaseContext
    {
        private readonly List<IDomainEvent> _recordedEvents = [];

        public StubTickPhaseContext(
            TickPhase phase,
            int tickNumber,
            SectorBounds sectorBounds,
            IReadOnlyList<FleetAggregate> fleets)
        {
            SessionId = SessionId.New();
            TickNumber = tickNumber;
            Phase = phase;
            SectorBounds = sectorBounds;
            OccurredAtUtc = BaseTimestamp;
            RandomSource = new SeededRandomSource(1);
            CollisionDetector = new ContinuousCollisionDetector();
            Fleets = fleets;
            ShipTrajectories = [];
            MissileTrajectories = [];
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

        public bool TryGetScheduledMissileImpactTime(MissileId missileId, out double timeOfImpact)
        {
            timeOfImpact = default;
            return false;
        }

        public DomainResult QueueShipDamage(ShipId shipId, int rawDamage)
        {
            return DomainResult.Success();
        }

        public DomainResult DeactivateMissile(MissileId missileId, MissileDeactivationReason reason)
        {
            return DomainResult.Success();
        }

        public void RecordDomainEvent(IDomainEvent domainEvent)
        {
            _recordedEvents.Add(domainEvent);
        }
    }
}
