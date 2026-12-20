using SpaceBattle.BattleCore.Abstractions;
using SpaceBattle.BattleCore.Catalogs;
using SpaceBattle.BattleCore.Commands;
using SpaceBattle.BattleCore.Damage;
using SpaceBattle.BattleCore.Entities;
using SpaceBattle.BattleCore.Extensions;
using SpaceBattle.BattleCore.Physics;
using SpaceBattle.BattleCore.Policies;
using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.BattleCore.Session;
using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Tests.EndToEnd;

/// <summary>
/// End-to-end scenario, Proxy-agent, determinism, HS-6, and HS-7 regression tests covering Context 3 Flows 3.1-3.12.
/// </summary>
public sealed class BattleCoreEndToEndTests
{
    private static readonly SessionId DeterministicSessionId = SessionId.Parse("10000000-0000-0000-0000-000000000001");
    private static readonly SeasonId DeterministicSeasonId = SeasonId.Create("2026-S1");
    private static readonly FleetId AlphaFleetId = FleetId.Parse("20000000-0000-0000-0000-000000000001");
    private static readonly FleetId BetaFleetId = FleetId.Parse("20000000-0000-0000-0000-000000000002");
    private static readonly PlayerId AlphaPlayerId = PlayerId.Parse("30000000-0000-0000-0000-000000000001");
    private static readonly PlayerId BetaPlayerId = PlayerId.Parse("30000000-0000-0000-0000-000000000002");
    private static readonly ShipId AlphaShip1 = ShipId.Parse("40000000-0000-0000-0000-000000000001");
    private static readonly ShipId AlphaShip2 = ShipId.Parse("40000000-0000-0000-0000-000000000002");
    private static readonly ShipId BetaShip1 = ShipId.Parse("50000000-0000-0000-0000-000000000001");
    private static readonly ShipId BetaShip2 = ShipId.Parse("50000000-0000-0000-0000-000000000002");

    [Fact]
    public async Task FullMultiShipBattle_RotateMoveLaunchAndDestroyFleet_ShouldPublishVictoryCompletedEvent()
    {
        WeaponTypeId torpedoId = WeaponTypeId.Create("torpedo");

        // Alpha starts facing North (direction 2), turns CW twice to face East (direction 0), moves, and fires torpedoes.
        ScriptedBotCommandSource alphaBot = new ScriptedBotCommandSource(
            defaultHandler: _ => [LaunchMissileCommand.Create(AlphaShip1, torpedoId).Value])
            .OnTick(1, RotateShipCommand.Create(AlphaShip1, RotationDirection.Clockwise, 2).Value)
            .OnTick(2, MoveShipCommand.Create(AlphaShip1).Value);

        ScriptedBotCommandSource betaBot = ScriptedBotCommandSource.Idle();

        BattleScenarioBuilder scenario = new BattleScenarioBuilder()
            .WithSession(
                DeterministicSessionId,
                DeterministicSeasonId,
                SectorBounds.CreateFromSize(200.0, 200.0).Value,
                maxTicks: 25,
                seed: 1337,
                isRated: true)
            .WithShipClass("corvette", "Corvette", maxHull: 60, maxShield: 30, speed: 10.0, hitboxRadius: 3.0)
            .WithWeapon("torpedo", "Heavy Torpedo", damage: 50, missileSpeed: 20.0, blastRadius: 2.0, cooldownTicks: 1)
            .WithFirstFleet(AlphaFleetId, AlphaPlayerId, alphaBot)
            .WithSecondFleet(BetaFleetId, BetaPlayerId, betaBot)
            .AddFirstFleetShip(AlphaShip1, "corvette", x: 20.0, y: 100.0, direction: 2)
            .AddSecondFleetShip(BetaShip1, "corvette", x: 90.0, y: 100.0, direction: 4);

        BattleSession session = scenario.Build();
        Assert.Equal(BattleSessionStatus.Running, session.Status);

        DomainResult<IReadOnlyList<TickExecutionReport>> runResult = session.RunToCompletion();
        Assert.True(runResult.IsSuccess);
        IReadOnlyList<TickExecutionReport> reports = runResult.Value;
        Assert.NotEmpty(reports);

        Assert.Equal(BattleSessionStatus.Completed, session.Status);
        Assert.Equal(VictoryEvaluationStatus.Victory, session.Outcome.Status);
        Assert.Equal(AlphaFleetId, session.Outcome.WinnerFleetId);
        Assert.Equal(AlphaPlayerId, session.Outcome.WinnerPlayerId);

        // Verify all key domain events across Flows 3.1-3.6, 3.9, 3.11 occurred
        Assert.Contains(session.DomainEvents, static e => e is BattleSessionInitializedEvent);
        Assert.Contains(session.DomainEvents, static e => e is BattleTickIncrementedEvent);
        Assert.Contains(session.DomainEvents, static e => e is ShipRotatedEvent);
        Assert.Contains(session.DomainEvents, static e => e is ShipMovedEvent);
        Assert.Contains(session.DomainEvents, static e => e is MissileLaunchedEvent);
        Assert.Contains(session.DomainEvents, static e => e is MissileMovedEvent);
        Assert.Contains(session.DomainEvents, static e => e is CollisionDetectedEvent);
        Assert.Contains(session.DomainEvents, static e => e is DirectHitRecordedEvent);
        Assert.Contains(session.DomainEvents, static e => e is ShipDamagedEvent);
        Assert.Contains(session.DomainEvents, static e => e is ShipDestroyedEvent);
        Assert.Contains(session.DomainEvents, static e => e is FleetDestroyedEvent);
        Assert.Contains(session.DomainEvents, static e => e is BattleOutcomeEvaluatedEvent);
        Assert.Contains(session.DomainEvents, static e => e is BattleSessionFinishedEvent);

        // Publish integration event across Context 3 -> Context 5 boundary
        RecordingIntegrationEventPublisher publisher = new();
        DomainResult publishResult = await session.PublishCompletionAsync(publisher);
        Assert.True(publishResult.IsSuccess);

        BattleSessionCompletedEvent completed = Assert.IsType<BattleSessionCompletedEvent>(
            Assert.Single(publisher.PublishedEvents));

        Assert.Equal(DeterministicSessionId, completed.SessionId);
        Assert.Equal(DeterministicSeasonId, completed.SeasonId);
        Assert.Equal(AlphaPlayerId, completed.FirstPlayerId);
        Assert.Equal(BetaPlayerId, completed.SecondPlayerId);
        Assert.Equal(BattleOutcome.Victory, completed.Outcome);
        Assert.Equal(AlphaPlayerId, completed.WinnerId);
        Assert.Equal(BetaPlayerId, completed.LoserId);
        Assert.True(completed.IsRated);
        Assert.Equal(session.CurrentTick, completed.TotalTicks);
    }

    [Fact]
    public void ProxyAgentScenario_IdleTargetFleetVsScriptedAttacker_ShouldDestroyAllEnemyShipsAndWin()
    {
        // PRAC06 integration testing pattern: silent Proxy agent #1 with 2 stationary ships
        // vs deterministic Proxy agent #2 engaging both targets sequentially until total victory.
        WeaponTypeId laserId = WeaponTypeId.Create("laser");

        ScriptedBotCommandSource idleTargetProxy = ScriptedBotCommandSource.Idle();
        ScriptedBotCommandSource attackerProxy = new(context =>
        {
            ShipTelemetry attacker = context.FriendlyShips[0];
            if (context.VisibleEnemyShips.Count == 0)
            {
                return [];
            }

            ShipTelemetry primaryTarget = context.VisibleEnemyShips[0];
            if (System.Math.Abs(attacker.Position.Y - primaryTarget.Position.Y) > 1.0)
            {
                // Target is above attacker (Y = 140 vs 60): face North (dir 2) and move up, then face East (dir 0)
                if (attacker.Heading.Direction != 2)
                {
                    return [RotateShipCommand.Create(attacker.Id, RotationDirection.CounterClockwise, 2).Value];
                }

                return [MoveShipCommand.Create(attacker.Id).Value];
            }

            if (attacker.Heading.Direction != 0)
            {
                return [RotateShipCommand.Create(attacker.Id, RotationDirection.Clockwise, 2).Value];
            }

            return [LaunchMissileCommand.Create(attacker.Id, laserId).Value];
        });

        BattleScenarioBuilder scenario = new BattleScenarioBuilder()
            .WithSession(
                DeterministicSessionId,
                DeterministicSeasonId,
                SectorBounds.CreateFromSize(200.0, 200.0).Value,
                maxTicks: 40,
                seed: 777)
            .WithShipClass("destroyer", "Destroyer", maxHull: 40, maxShield: 0, speed: 20.0, hitboxRadius: 3.0)
            .WithWeapon("laser", "Pulse Laser", damage: 40, missileSpeed: 30.0, blastRadius: 2.0, cooldownTicks: 0)
            .WithFirstFleet(AlphaFleetId, AlphaPlayerId, idleTargetProxy)
            .WithSecondFleet(BetaFleetId, BetaPlayerId, attackerProxy)
            .AddFirstFleetShip(AlphaShip1, "destroyer", x: 100.0, y: 60.0, direction: 4)
            .AddFirstFleetShip(AlphaShip2, "destroyer", x: 100.0, y: 140.0, direction: 4)
            .AddSecondFleetShip(BetaShip1, "destroyer", x: 20.0, y: 60.0, direction: 0);

        BattleSession session = scenario.Build();
        DomainResult<IReadOnlyList<TickExecutionReport>> result = session.RunToCompletion();

        Assert.True(result.IsSuccess);
        Assert.Equal(BattleSessionStatus.Completed, session.Status);
        Assert.Equal(VictoryEvaluationStatus.Victory, session.Outcome.Status);
        Assert.Equal(BetaFleetId, session.Outcome.WinnerFleetId);
        Assert.Equal(BetaPlayerId, session.Outcome.WinnerPlayerId);
        Assert.True(session.Fleets[0].IsDestroyed);
        Assert.Equal(1, session.Fleets[1].AliveShipCount);
        Assert.NotEmpty(idleTargetProxy.ObservedContexts);
        Assert.NotEmpty(attackerProxy.ObservedContexts);
    }

    [Fact]
    public void SymmetricMultiShipDuel_ReversedParticipantOrder_ShouldYieldIdenticalDraw_HS6()
    {
        BattleSession forwardOrder = BuildSymmetricDuel(registerSecondFirst: false);
        BattleSession reversedOrder = BuildSymmetricDuel(registerSecondFirst: true);

        IReadOnlyList<TickExecutionReport> forwardReports = forwardOrder.RunToCompletion().Value;
        IReadOnlyList<TickExecutionReport> reversedReports = reversedOrder.RunToCompletion().Value;

        Assert.Equal(BattleSessionStatus.Completed, forwardOrder.Status);
        Assert.Equal(BattleSessionStatus.Completed, reversedOrder.Status);
        Assert.Equal(VictoryEvaluationStatus.Draw, forwardOrder.Outcome.Status);
        Assert.Equal(VictoryDrawReason.MutualDestruction, forwardOrder.Outcome.DrawReason);
        Assert.Equal(forwardOrder.Outcome, reversedOrder.Outcome);

        Assert.Equal(forwardReports.Count, reversedReports.Count);
        for (int i = 0; i < forwardReports.Count; i++)
        {
            AssertRadarSnapshotsIdentical(forwardReports[i].RadarSnapshot, reversedReports[i].RadarSnapshot);
        }

        AssertCompletedEventsEquivalent(forwardOrder.CompletedEvent!, reversedOrder.CompletedEvent!);
    }

    [Fact]
    public void HighSpeedRailgunTunneling_InFullBattleSession_ShouldInterceptMovingTarget_HS7()
    {
        // Missile velocity V = 250 >> 2 * (R_ship + R_missile) = 10; moves across entire 200-unit sector in 1 tick
        // while enemy ship crosses its trajectory vertically – CCD must intercept before OutOfBounds.
        WeaponTypeId railgunId = WeaponTypeId.Create("railgun");

        ScriptedBotCommandSource sniperBot = new ScriptedBotCommandSource()
            .OnTick(1, LaunchMissileCommand.Create(AlphaShip1, railgunId).Value);

        ScriptedBotCommandSource crossingTargetBot = new ScriptedBotCommandSource()
            .OnTick(1, MoveShipCommand.Create(BetaShip1).Value);

        BattleScenarioBuilder scenario = new BattleScenarioBuilder()
            .WithSession(
                DeterministicSessionId,
                DeterministicSeasonId,
                SectorBounds.CreateFromSize(200.0, 200.0).Value,
                maxTicks: 10,
                seed: 999)
            .WithShipClass("interceptor", "Interceptor", maxHull: 50, maxShield: 20, speed: 10.0, hitboxRadius: 3.0)
            .WithWeapon("railgun", "Hypersonic Railgun", damage: 100, missileSpeed: 250.0, blastRadius: 2.0, cooldownTicks: 0)
            .WithFirstFleet(AlphaFleetId, AlphaPlayerId, sniperBot)
            .WithSecondFleet(BetaFleetId, BetaPlayerId, crossingTargetBot)
            .AddFirstFleetShip(AlphaShip1, "interceptor", x: 10.0, y: 100.0, direction: 0)
            .AddSecondFleetShip(BetaShip1, "interceptor", x: 110.0, y: 96.0, direction: 2);

        BattleSession session = scenario.Build();
        IReadOnlyList<TickExecutionReport> reports = session.RunToCompletion().Value;

        Assert.Equal(BattleSessionStatus.Completed, session.Status);
        Assert.Equal(VictoryEvaluationStatus.Victory, session.Outcome.Status);
        Assert.Equal(AlphaFleetId, session.Outcome.WinnerFleetId);
        Assert.Single(reports);

        MissileDeactivatedEvent deactivation = Assert.Single(session.DomainEvents.OfType<MissileDeactivatedEvent>());
        Assert.Equal(MissileDeactivationReason.HitTarget, deactivation.Reason);
    }

    [Fact]
    public void DeterministicReplay_TwoIndependentRunsWithSameSeed_ShouldProduceIdenticalSnapshotsAndEvents()
    {
        BattleSession firstRun = BuildComplexDeterministicBattle(seed: 424242);
        BattleSession secondRun = BuildComplexDeterministicBattle(seed: 424242);

        IReadOnlyList<TickExecutionReport> firstReports = firstRun.RunToCompletion().Value;
        IReadOnlyList<TickExecutionReport> secondReports = secondRun.RunToCompletion().Value;

        Assert.Equal(firstReports.Count, secondReports.Count);
        Assert.True(firstReports.Count >= 4);

        for (int i = 0; i < firstReports.Count; i++)
        {
            TickExecutionReport a = firstReports[i];
            TickExecutionReport b = secondReports[i];

            Assert.Equal(a.TickNumber, b.TickNumber);
            Assert.Equal(a.Status, b.Status);
            Assert.Equal(a.Outcome, b.Outcome);
            AssertRadarSnapshotsIdentical(a.RadarSnapshot, b.RadarSnapshot);
            AssertEventStreamsEquivalent(a.TickEvents, b.TickEvents);
        }

        AssertEventStreamsEquivalent(firstRun.DomainEvents, secondRun.DomainEvents);
        AssertCompletedEventsEquivalent(firstRun.CompletedEvent!, secondRun.CompletedEvent!);
    }

    [Fact]
    public async Task ReadinessViolations_OverlappingOrMismatchedFleets_ShouldCancelSession_Flow310()
    {
        // Case 1: Overlapping ships across fleets on the arena
        BattleScenarioBuilder overlappingScenario = new BattleScenarioBuilder()
            .WithShipClass("cruiser", "Cruiser", maxHull: 100, maxShield: 50, speed: 5.0, hitboxRadius: 6.0)
            .WithWeapon("torpedo", "Torpedo", damage: 30, missileSpeed: 15.0, blastRadius: 1.0)
            .AddFirstFleetShip(AlphaShip1, "cruiser", x: 50.0, y: 50.0, direction: 0)
            .AddSecondFleetShip(BetaShip1, "cruiser", x: 55.0, y: 50.0, direction: 4);

        BattleSession cancelledOverlap = overlappingScenario.Build();
        Assert.Equal(BattleSessionStatus.Cancelled, cancelledOverlap.Status);
        Assert.Equal("FleetComposition.OverlappingShipsAcrossFleets", cancelledOverlap.CancellationReason!.Code);
        Assert.Contains(cancelledOverlap.DomainEvents, static e => e is BattleSessionCancelledEvent);
        Assert.Equal("BattleSession.NotRunning", cancelledOverlap.StepTick().Error!.Code);
        Assert.Equal("BattleSession.NotRunning", cancelledOverlap.RunToCompletion().Error!.Code);

        RecordingIntegrationEventPublisher publisher = new();
        Assert.Equal("BattleSession.NotCompleted", (await cancelledOverlap.PublishCompletionAsync(publisher)).Error!.Code);
        Assert.Empty(publisher.PublishedEvents);

        // Case 2: Fleet placed inside different SectorBounds than session configuration
        BattleScenarioBuilder mismatchedBoundsScenario = new BattleScenarioBuilder()
            .WithSession(
                DeterministicSessionId,
                DeterministicSeasonId,
                SectorBounds.CreateFromSize(200.0, 200.0).Value)
            .WithShipClass("cruiser", "Cruiser", maxHull: 100, maxShield: 50, speed: 5.0, hitboxRadius: 4.0)
            .WithWeapon("torpedo", "Torpedo", damage: 30, missileSpeed: 15.0, blastRadius: 1.0)
            .WithFirstFleet(
                AlphaFleetId,
                AlphaPlayerId,
                ScriptedBotCommandSource.Idle(),
                overrideBounds: SectorBounds.CreateFromSize(100.0, 100.0).Value)
            .AddFirstFleetShip(AlphaShip1, "cruiser", x: 20.0, y: 20.0, direction: 0)
            .AddSecondFleetShip(BetaShip1, "cruiser", x: 150.0, y: 150.0, direction: 4);

        BattleSession cancelledMismatch = mismatchedBoundsScenario.Build();
        Assert.Equal(BattleSessionStatus.Cancelled, cancelledMismatch.Status);
        Assert.Equal("BattleSession.SectorBoundsMismatch", cancelledMismatch.CancellationReason!.Code);
    }

    [Fact]
    public void PeriodicSensorsAndMacroCommand_InFullBattle_ShouldUpdateVisibilityOnScheduleAndExecuteCompositeOrders_Flow312()
    {
        WeaponTypeId torpedoId = WeaponTypeId.Create("torpedo");

        // Alpha starts at x = 20 facing North (dir 2); enemy is at x = 90 (distance = 70 > visionRadius = 60).
        // Tick 1: MacroBattleCommand rotates CW 2 steps (faces East) and moves +15 (x = 35, dist = 55 <= 60).
        // Sensors refresh every 2 ticks -> on tick 1 enemy is still invisible (cached from tick 0),
        // on tick 2 sensors refresh and reveal enemy -> bot launches missile!
        MacroBattleCommand openingMacro = MacroBattleCommand.Create(
            AlphaShip1,
            [
                RotateShipCommand.Create(AlphaShip1, RotationDirection.Clockwise, 2).Value,
                MoveShipCommand.Create(AlphaShip1).Value,
            ]).Value;

        ScriptedBotCommandSource alphaBot = new ScriptedBotCommandSource(context =>
            context.VisibleEnemyShips.Count > 0
                ? [LaunchMissileCommand.Create(AlphaShip1, torpedoId).Value]
                : [])
            .OnTick(1, openingMacro);

        BattleScenarioBuilder scenario = new BattleScenarioBuilder()
            .WithSession(
                DeterministicSessionId,
                DeterministicSeasonId,
                SectorBounds.CreateFromSize(200.0, 200.0).Value,
                maxTicks: 15,
                seed: 55)
            .WithShipClass("scout", "Scout", maxHull: 40, maxShield: 10, speed: 15.0, hitboxRadius: 3.0)
            .WithWeapon("torpedo", "Torpedo", damage: 50, missileSpeed: 30.0, blastRadius: 2.0, cooldownTicks: 0)
            .WithFirstFleet(AlphaFleetId, AlphaPlayerId, alphaBot)
            .WithSecondFleet(BetaFleetId, BetaPlayerId, ScriptedBotCommandSource.Idle())
            .AddFirstFleetShip(AlphaShip1, "scout", x: 20.0, y: 100.0, direction: 2)
            .AddSecondFleetShip(BetaShip1, "scout", x: 90.0, y: 100.0, direction: 4)
            .WithSensorProfile(visionRadius: 60.0, refreshIntervalTicks: 2);

        BattleSession session = scenario.Build();

        // Tick 1: macro executes; sensors were NOT refreshed (1 % 2 != 0), so enemy was invisible to bot on tick 1
        TickExecutionReport tick1 = session.StepTick().Value;
        Assert.Empty(alphaBot.ObservedContexts[0].VisibleEnemyShips);
        Assert.Equal(Vector2D.Create(35.0, 100.0).Value, tick1.RadarSnapshot.Fleets[0].Ships[0].Position);
        Assert.Equal(0, tick1.RadarSnapshot.Fleets[0].Ships[0].Heading.Direction);
        Assert.Empty(tick1.RadarSnapshot.ActiveMissiles);

        // Tick 2: sensors refresh (2 % 2 == 0) before bot decision -> enemy is now visible -> bot launches missile
        TickExecutionReport tick2 = session.StepTick().Value;
        Assert.Single(alphaBot.ObservedContexts[1].VisibleEnemyShips);
        Assert.Single(tick2.RadarSnapshot.ActiveMissiles);

        // Remaining ticks finish the battle with Alpha victory
        _ = session.RunToCompletion().Value;
        Assert.Equal(BattleSessionStatus.Completed, session.Status);
        Assert.Equal(AlphaFleetId, session.Outcome.WinnerFleetId);
    }

    private static BattleSession BuildSymmetricDuel(bool registerSecondFirst)
    {
        WeaponTypeId torpedoId = WeaponTypeId.Create("torpedo");

        ScriptedBotCommandSource alphaBot = new ScriptedBotCommandSource()
            .OnTick(
                1,
                LaunchMissileCommand.Create(AlphaShip1, torpedoId).Value,
                LaunchMissileCommand.Create(AlphaShip2, torpedoId).Value);

        ScriptedBotCommandSource betaBot = new ScriptedBotCommandSource()
            .OnTick(
                1,
                LaunchMissileCommand.Create(BetaShip1, torpedoId).Value,
                LaunchMissileCommand.Create(BetaShip2, torpedoId).Value);

        return new BattleScenarioBuilder()
            .WithSession(
                DeterministicSessionId,
                DeterministicSeasonId,
                SectorBounds.CreateFromSize(200.0, 200.0).Value,
                maxTicks: 20,
                seed: 2026)
            .WithShipClass("duelist", "Duelist", maxHull: 50, maxShield: 20, speed: 5.0, hitboxRadius: 3.0)
            .WithWeapon("torpedo", "Fatal Torpedo", damage: 100, missileSpeed: 25.0, blastRadius: 2.0, cooldownTicks: 0)
            .WithFirstFleet(AlphaFleetId, AlphaPlayerId, alphaBot)
            .WithSecondFleet(BetaFleetId, BetaPlayerId, betaBot)
            .AddFirstFleetShip(AlphaShip1, "duelist", x: 50.0, y: 60.0, direction: 0)
            .AddFirstFleetShip(AlphaShip2, "duelist", x: 50.0, y: 140.0, direction: 0)
            .AddSecondFleetShip(BetaShip1, "duelist", x: 100.0, y: 60.0, direction: 4)
            .AddSecondFleetShip(BetaShip2, "duelist", x: 100.0, y: 140.0, direction: 4)
            .RegisterSecondParticipantFirst(registerSecondFirst)
            .Build();
    }

    private static BattleSession BuildComplexDeterministicBattle(int seed)
    {
        WeaponTypeId plasmaId = WeaponTypeId.Create("plasma");

        ScriptedBotCommandSource alphaBot = new ScriptedBotCommandSource(
            defaultHandler: _ =>
            [
                LaunchMissileCommand.Create(AlphaShip1, plasmaId).Value,
                MoveShipCommand.Create(AlphaShip2).Value,
            ])
            .OnTick(
                1,
                MoveShipCommand.Create(AlphaShip1).Value,
                RotateShipCommand.Create(AlphaShip2, RotationDirection.CounterClockwise, 1).Value)
            .OnTick(
                2,
                LaunchMissileCommand.Create(AlphaShip1, plasmaId).Value,
                LaunchMissileCommand.Create(AlphaShip2, plasmaId).Value);

        ScriptedBotCommandSource betaBot = new ScriptedBotCommandSource(
            defaultHandler: _ =>
            [
                LaunchMissileCommand.Create(BetaShip1, plasmaId).Value,
                RotateShipCommand.Create(BetaShip2, RotationDirection.Clockwise, 1).Value,
            ])
            .OnTick(
                1,
                MoveShipCommand.Create(BetaShip1).Value,
                MoveShipCommand.Create(BetaShip2).Value);

        BattleScenarioBuilder builder = new();
        DamageModelConfig damageConfig = DamageModelConfig.Create(
            shieldMultiplier: 1.0,
            hullMultiplier: 1.0,
            shieldPenetrationRatio: 0.2).Value;
        ShieldFirstDamageModel damageModel = ShieldFirstDamageModel.Create(damageConfig, builder.Clock).Value;

        return builder
            .WithSession(
                DeterministicSessionId,
                DeterministicSeasonId,
                SectorBounds.CreateFromSize(300.0, 300.0).Value,
                maxTicks: 25,
                seed: seed,
                isRated: true)
            .WithShipClass("frigate", "Frigate", maxHull: 80, maxShield: 40, speed: 6.0, hitboxRadius: 3.0)
            .WithWeapon("plasma", "Plasma Bolt", damage: 35, missileSpeed: 20.0, blastRadius: 2.0, cooldownTicks: 1)
            .WithFirstFleet(AlphaFleetId, AlphaPlayerId, alphaBot)
            .WithSecondFleet(BetaFleetId, BetaPlayerId, betaBot)
            .AddFirstFleetShip(AlphaShip1, "frigate", x: 40.0, y: 120.0, direction: 0)
            .AddFirstFleetShip(AlphaShip2, "frigate", x: 40.0, y: 180.0, direction: 0)
            .AddSecondFleetShip(BetaShip1, "frigate", x: 160.0, y: 120.0, direction: 4)
            .AddSecondFleetShip(BetaShip2, "frigate", x: 160.0, y: 180.0, direction: 4)
            .WithDamageModel(damageModel)
            .WithSensorProfile(visionRadius: 250.0, refreshIntervalTicks: 2)
            .WithRulePipeline(new DeterministicRandomSamplingHook())
            .Build();
    }

    private static void AssertRadarSnapshotsIdentical(SectorRadarSnapshot expected, SectorRadarSnapshot actual)
    {
        Assert.Equal(expected.SessionId, actual.SessionId);
        Assert.Equal(expected.TickNumber, actual.TickNumber);
        Assert.Equal(expected.Status, actual.Status);
        Assert.Equal(expected.SectorBounds, actual.SectorBounds);
        Assert.Equal(expected.Outcome, actual.Outcome);

        Assert.Equal(expected.Fleets.Count, actual.Fleets.Count);
        for (int f = 0; f < expected.Fleets.Count; f++)
        {
            FleetTelemetrySnapshot ef = expected.Fleets[f];
            FleetTelemetrySnapshot af = actual.Fleets[f];

            Assert.Equal(ef.FleetId, af.FleetId);
            Assert.Equal(ef.PlayerId, af.PlayerId);
            Assert.Equal(ef.AliveShipCount, af.AliveShipCount);
            Assert.Equal(ef.TotalShipCount, af.TotalShipCount);
            Assert.Equal(ef.IsDestroyed, af.IsDestroyed);
            Assert.Equal(ef.Ships, af.Ships);
            Assert.Equal(ef.Visibility.ObserverFleetId, af.Visibility.ObserverFleetId);
            Assert.Equal(ef.Visibility.ComputedAtTick, af.Visibility.ComputedAtTick);
            Assert.Equal(ef.Visibility.VisibleEnemyShips, af.Visibility.VisibleEnemyShips);
            Assert.Equal(ef.Visibility.VisibleMissiles, af.Visibility.VisibleMissiles);
        }

        Assert.Equal(expected.ActiveMissiles, actual.ActiveMissiles);
    }

    private static void AssertEventStreamsEquivalent(
        IReadOnlyList<IDomainEvent> expected,
        IReadOnlyList<IDomainEvent> actual)
    {
        Assert.Equal(expected.Count, actual.Count);
        for (int i = 0; i < expected.Count; i++)
        {
            Assert.Equal(expected[i].GetType(), actual[i].GetType());
            Assert.Equal(expected[i].OccurredAtUtc, actual[i].OccurredAtUtc);
        }
    }

    private static void AssertCompletedEventsEquivalent(
        BattleSessionCompletedEvent expected,
        BattleSessionCompletedEvent actual)
    {
        Assert.Equal(expected.SessionId, actual.SessionId);
        Assert.Equal(expected.SeasonId, actual.SeasonId);
        Assert.Equal(expected.FirstPlayerId, actual.FirstPlayerId);
        Assert.Equal(expected.SecondPlayerId, actual.SecondPlayerId);
        Assert.Equal(expected.Outcome, actual.Outcome);
        Assert.Equal(expected.WinnerId, actual.WinnerId);
        Assert.Equal(expected.LoserId, actual.LoserId);
        Assert.Equal(expected.IsRated, actual.IsRated);
        Assert.Equal(expected.TotalTicks, actual.TotalTicks);
        Assert.Equal(expected.OccurredAtUtc, actual.OccurredAtUtc);
    }

    private sealed class DeterministicRandomSamplingHook : IRuleExecutionPipeline
    {
        public ActionInterceptionDecision BeforeAction(BattleActionContext context)
        {
            return ActionInterceptionDecision.Allow();
        }

        public void AfterActionCommitted(BattleActionContext context)
        {
        }

        public void OnTickPhase(ITickPhaseContext context)
        {
            if (context.Phase == TickPhase.CollisionResolution)
            {
                int bonusRoll = context.RandomSource.NextInt(0, 3);
                if (bonusRoll > 0 && context.Fleets[0].Ships[0].IsAlive)
                {
                    _ = context.QueueShipDamage(context.Fleets[0].Ships[0].Id, bonusRoll);
                }
            }
        }
    }
}
