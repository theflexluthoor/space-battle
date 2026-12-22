using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Serialization;

using SpaceBattle.BattleCore.Abstractions;
using SpaceBattle.BattleCore.Catalogs;
using SpaceBattle.BattleCore.Commands;
using SpaceBattle.BattleCore.Damage;
using SpaceBattle.BattleCore.Entities;
using SpaceBattle.BattleCore.Extensions;
using SpaceBattle.BattleCore.Physics;
using SpaceBattle.BattleCore.Policies;
using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.BattleCore.Randomness;
using SpaceBattle.BattleCore.Session;
using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Tests;

public sealed class BattleSessionTests
{
    private static readonly DateTimeOffset BaseTimestamp = new(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);
    private static readonly SectorBounds StandardArena = SectorBounds.CreateFromSize(200.0, 200.0).Value;
    private static readonly WeaponTypeId LaserWeaponId = WeaponTypeId.Create("laser");
    private static readonly WeaponTypeId FastTorpedoWeaponId = WeaponTypeId.Create("fast-torpedo");
    private static readonly WeaponTypeId DraftWeaponId = WeaponTypeId.Create("draft-weapon");

    [Fact]
    public void BattleSessionConfig_Create_ShouldValidateAllInvariants()
    {
        SessionId sessionId = SessionId.New();
        SeasonId seasonId = SeasonId.Create("2026-s1");

        Assert.Equal("BattleSessionConfig.EmptySessionId",
            BattleSessionConfig.Create(default, seasonId, StandardArena, 10, 42).Error!.Code);
        Assert.Equal("BattleSessionConfig.EmptySeasonId",
            BattleSessionConfig.Create(sessionId, default, StandardArena, 10, 42).Error!.Code);
        Assert.Equal("BattleSessionConfig.InvalidSectorBounds",
            BattleSessionConfig.Create(sessionId, seasonId, default, 10, 42).Error!.Code);
        Assert.Equal("BattleSessionConfig.InvalidMaxTicks",
            BattleSessionConfig.Create(sessionId, seasonId, StandardArena, 0, 42).Error!.Code);
        Assert.Equal("BattleSessionConfig.InvalidMaxTicks",
            BattleSessionConfig.Create(sessionId, seasonId, StandardArena, -3, 42).Error!.Code);

        DomainResult<BattleSessionConfig> created = BattleSessionConfig.Create(
            sessionId, seasonId, StandardArena, maxTicks: 25, seed: 777, isRated: false);

        Assert.True(created.IsSuccess);
        BattleSessionConfig config = created.Value;
        Assert.Equal(sessionId, config.SessionId);
        Assert.Equal(seasonId, config.SeasonId);
        Assert.Equal(StandardArena, config.SectorBounds);
        Assert.Equal(25, config.MaxTicks);
        Assert.Equal(777, config.Seed);
        Assert.False(config.IsRated);
    }

    [Fact]
    public void BattleFleetParticipantAndSessionCreate_ShouldValidateNullArguments()
    {
        FixedTimeProvider clock = new(BaseTimestamp);
        WeaponCatalog weapons = CreateWeaponCatalog(clock);
        ShipClass corvette = CreateShipClass();
        FleetComposition compA = BuildSingleShipFleet(
            FleetId.Parse("00000000-0000-0000-0000-000000000001"),
            PlayerId.Parse("00000000-0000-0000-0000-000000000011"),
            ShipId.Parse("00000000-0000-0000-0000-000000000101"),
            corvette,
            Vector2D.Create(20.0, 100.0).Value,
            DiscreteAngle.Create(0, 8).Value);
        FleetComposition compB = BuildSingleShipFleet(
            FleetId.Parse("00000000-0000-0000-0000-000000000002"),
            PlayerId.Parse("00000000-0000-0000-0000-000000000012"),
            ShipId.Parse("00000000-0000-0000-0000-000000000102"),
            corvette,
            Vector2D.Create(180.0, 100.0).Value,
            DiscreteAngle.Create(4, 8).Value);

        DelegateBotCommandSource idleBot = new(_ => Array.Empty<IBattleCommand>());
        BattleFleetParticipant partA = new(compA, idleBot);
        BattleFleetParticipant partB = new(compB, idleBot);
        BattleSessionConfig config = CreateConfig();
        DomainError reason = new("Readiness.Failed", "Invalid fleet.");

        Assert.Throws<ArgumentNullException>(() => new BattleFleetParticipant(null!, idleBot));
        Assert.Throws<ArgumentNullException>(() => new BattleFleetParticipant(compA, null!));

        Assert.Throws<ArgumentNullException>(() => BattleSession.Create(null!, partA, partB, weapons, clock));
        Assert.Throws<ArgumentNullException>(() => BattleSession.Create(config, null!, partB, weapons, clock));
        Assert.Throws<ArgumentNullException>(() => BattleSession.Create(config, partA, null!, weapons, clock));
        Assert.Throws<ArgumentNullException>(() => BattleSession.Create(config, partA, partB, null!, clock));
        Assert.Throws<ArgumentNullException>(() => BattleSession.Create(config, partA, partB, weapons, null!));

        Assert.Throws<ArgumentNullException>(() => BattleSession.CreateCancelled(null!, reason, clock));
        Assert.Throws<ArgumentNullException>(() => BattleSession.CreateCancelled(config, null!, clock));
        Assert.Throws<ArgumentNullException>(() => BattleSession.CreateCancelled(config, reason, null!));
    }

    [Fact]
    public async Task BattleSession_ReadinessViolations_ShouldCancelSessionAndRejectExecution()
    {
        FixedTimeProvider clock = new(BaseTimestamp);
        WeaponCatalog weapons = CreateWeaponCatalog(clock);
        ShipClass corvette = CreateShipClass();
        DelegateBotCommandSource idleBot = new(_ => Array.Empty<IBattleCommand>());
        BattleSessionConfig config = CreateConfig();

        SectorBounds smallerArena = SectorBounds.CreateFromSize(100.0, 100.0).Value;
        FleetComposition smallBoundsA = BuildSingleShipFleet(
            FleetId.New(), PlayerId.New(), ShipId.New(), corvette,
            Vector2D.Create(20.0, 20.0).Value, DiscreteAngle.Create(0, 8).Value, smallerArena);
        FleetComposition standardB = BuildSingleShipFleet(
            FleetId.New(), PlayerId.New(), ShipId.New(), corvette,
            Vector2D.Create(80.0, 80.0).Value, DiscreteAngle.Create(4, 8).Value, StandardArena);
        FleetComposition standardA = BuildSingleShipFleet(
            FleetId.New(), PlayerId.New(), ShipId.New(), corvette,
            Vector2D.Create(20.0, 20.0).Value, DiscreteAngle.Create(0, 8).Value, StandardArena);

        // 1. First fleet bounds mismatch
        BattleSession mismatchFirst = BattleSession.Create(
            config, new BattleFleetParticipant(smallBoundsA, idleBot), new BattleFleetParticipant(standardB, idleBot), weapons, clock);
        Assert.Equal(BattleSessionStatus.Cancelled, mismatchFirst.Status);
        Assert.Equal("BattleSession.SectorBoundsMismatch", mismatchFirst.CancellationReason!.Code);
        Assert.Single(mismatchFirst.DomainEvents);
        Assert.IsType<BattleSessionCancelledEvent>(mismatchFirst.DomainEvents[0]);

        // 2. Second fleet bounds mismatch
        BattleSession mismatchSecond = BattleSession.Create(
            config, new BattleFleetParticipant(standardA, idleBot), new BattleFleetParticipant(smallBoundsA, idleBot), weapons, clock);
        Assert.Equal(BattleSessionStatus.Cancelled, mismatchSecond.Status);
        Assert.Equal("BattleSession.SectorBoundsMismatch", mismatchSecond.CancellationReason!.Code);

        // 3. Cross-fleet overlap readiness violation (Flow 3.10)
        FleetComposition overlappingB = BuildSingleShipFleet(
            FleetId.New(), PlayerId.New(), ShipId.New(), corvette,
            Vector2D.Create(21.0, 20.0).Value, DiscreteAngle.Create(4, 8).Value, StandardArena);
        BattleSession overlapping = BattleSession.Create(
            config, new BattleFleetParticipant(standardA, idleBot), new BattleFleetParticipant(overlappingB, idleBot), weapons, clock);
        Assert.Equal(BattleSessionStatus.Cancelled, overlapping.Status);
        Assert.Equal("FleetComposition.OverlappingShipsAcrossFleets", overlapping.CancellationReason!.Code);

        // Cancelled session rejects stepping, running, and publishing, and still captures snapshot cleanly
        Assert.Equal("BattleSession.NotRunning", overlapping.StepTick().Error!.Code);
        Assert.Equal("BattleSession.NotRunning", overlapping.RunToCompletion().Error!.Code);

        RecordingPublisher publisher = new();
        await Assert.ThrowsAsync<ArgumentNullException>(() => overlapping.PublishCompletionAsync(null!));
        Assert.Equal("BattleSession.NotCompleted", (await overlapping.PublishCompletionAsync(publisher)).Error!.Code);
        Assert.Empty(publisher.PublishedEvents);

        SectorRadarSnapshot snapshot = overlapping.CaptureRadarSnapshot();
        Assert.Equal(BattleSessionStatus.Cancelled, snapshot.Status);
        Assert.Equal(0, snapshot.TickNumber);
        Assert.Empty(snapshot.Fleets);
        Assert.Empty(snapshot.ActiveMissiles);
    }

    [Fact]
    public void BattleSession_Create_ShouldCanonicalizeFleetOrderRegardlessOfRegistrationOrder()
    {
        FixedTimeProvider clock = new(BaseTimestamp);
        WeaponCatalog weapons = CreateWeaponCatalog(clock);
        ShipClass corvette = CreateShipClass();
        DelegateBotCommandSource idleBot = new(_ => Array.Empty<IBattleCommand>());

        FleetId lowFleetId = FleetId.Parse("00000000-0000-0000-0000-000000000001");
        FleetId highFleetId = FleetId.Parse("00000000-0000-0000-0000-000000000002");

        FleetComposition lowFleet = BuildSingleShipFleet(
            lowFleetId, PlayerId.Parse("00000000-0000-0000-0000-000000000011"),
            ShipId.New(), corvette, Vector2D.Create(20.0, 100.0).Value, DiscreteAngle.Create(0, 8).Value);
        FleetComposition highFleet = BuildSingleShipFleet(
            highFleetId, PlayerId.Parse("00000000-0000-0000-0000-000000000012"),
            ShipId.New(), corvette, Vector2D.Create(180.0, 100.0).Value, DiscreteAngle.Create(4, 8).Value);

        BattleSessionConfig config = CreateConfig();

        BattleSession normalOrder = BattleSession.Create(
            config, new BattleFleetParticipant(lowFleet, idleBot), new BattleFleetParticipant(highFleet, idleBot), weapons, clock);
        BattleSession swappedOrder = BattleSession.Create(
            config, new BattleFleetParticipant(highFleet, idleBot), new BattleFleetParticipant(lowFleet, idleBot), weapons, clock);

        Assert.Equal(lowFleetId, normalOrder.Fleets[0].Id);
        Assert.Equal(highFleetId, normalOrder.Fleets[1].Id);
        Assert.Equal(lowFleetId, swappedOrder.Fleets[0].Id);
        Assert.Equal(highFleetId, swappedOrder.Fleets[1].Id);

        BattleSessionInitializedEvent initEvent = Assert.IsType<BattleSessionInitializedEvent>(swappedOrder.DomainEvents[0]);
        Assert.Equal(lowFleetId, initEvent.FirstFleetId);
        Assert.Equal(highFleetId, initEvent.SecondFleetId);

        swappedOrder.ClearDomainEvents();
        Assert.Empty(swappedOrder.DomainEvents);
    }

    [Fact]
    public void StepTick_PeriodicSensorsNullCommandsAndCanonicalShipOrdering_ShouldWorkDeterministically()
    {
        FixedTimeProvider clock = new(BaseTimestamp);
        WeaponCatalog weapons = CreateWeaponCatalog(clock);
        ShipClass corvette = CreateShipClass(speed: 10.0);

        FleetId fleetAId = FleetId.Parse("00000000-0000-0000-0000-000000000001");
        FleetId fleetBId = FleetId.Parse("00000000-0000-0000-0000-000000000002");
        ShipId shipA1 = ShipId.Parse("00000000-0000-0000-0000-000000000101");
        ShipId shipA2 = ShipId.Parse("00000000-0000-0000-0000-000000000102");
        ShipId shipB1 = ShipId.Parse("00000000-0000-0000-0000-000000000201");

        FleetCompositionBuilder builderA = new();
        builderA
            .ForFleet(fleetAId, PlayerId.New())
            .WithinBounds(StandardArena)
            .AddShip(shipA2, corvette, Vector2D.Create(30.0, 120.0).Value, DiscreteAngle.Create(0, 8).Value)
            .AddShip(shipA1, corvette, Vector2D.Create(30.0, 80.0).Value, DiscreteAngle.Create(0, 8).Value);
        FleetComposition compA = builderA.Build().Value;

        FleetComposition compB = BuildSingleShipFleet(
            fleetBId, PlayerId.New(), shipB1, corvette,
            Vector2D.Create(150.0, 100.0).Value, DiscreteAngle.Create(4, 8).Value);

        List<ShipId> executedOrder = [];
        List<int> seenSensorTicks = [];

        DelegateBotCommandSource botA = new(ctx =>
        {
            seenSensorTicks.Add(ctx.TickNumber);
            // Deliberately supply commands in reverse ShipId order + a null entry
            return new IBattleCommand[]
            {
                null!,
                MoveShipCommand.Create(shipA2).Value,
                MoveShipCommand.Create(shipA1).Value,
            };
        });

        // Bot B returns null list to verify defensive handling
        DelegateBotCommandSource botB = new(_ => null!);

        PeriodicSensorPolicy sensorPolicy = PeriodicSensorPolicy
            .Create(SensorProfile.Create(visionRadius: 500.0, refreshIntervalTicks: 2).Value, clock)
            .Value;

        RecordingRulePipeline pipeline = new(onBefore: ctx =>
        {
            executedOrder.Add(ctx.ShipId);
            return ActionInterceptionDecision.Allow();
        });

        BattleSession session = BattleSession.Create(
            CreateConfig(maxTicks: 5),
            new BattleFleetParticipant(compA, botA),
            new BattleFleetParticipant(compB, botB),
            weapons,
            clock,
            new BattleSessionPolicies
            {
                SensorPolicy = sensorPolicy,
                RulePipeline = pipeline,
                CollisionDetector = new ContinuousCollisionDetector(),
                DamageModel = new ShieldFirstDamageModel(clock),
                VictoryPolicy = new StandardVictoryConditionsPolicy(),
                RandomSource = new SeededRandomSource(99),
            });

        // Tick 1: sensor interval is 2 -> keeps cached tick-0 visibility
        TickExecutionReport tick1 = session.StepTick().Value;
        Assert.Equal(1, tick1.TickNumber);
        Assert.Equal(0, tick1.RadarSnapshot.Fleets[0].Visibility.ComputedAtTick);
        Assert.Equal([shipA1, shipA2], executedOrder);

        // Tick 2: sensor interval is 2 -> refreshes visibility on tick 2
        TickExecutionReport tick2 = session.StepTick().Value;
        Assert.Equal(2, tick2.TickNumber);
        Assert.Equal(2, tick2.RadarSnapshot.Fleets[0].Visibility.ComputedAtTick);
        Assert.Equal([1, 2], seenSensorTicks);
    }

    [Fact]
    public void StepTick_CommandExecutionRejectionsAndInterceptions_ShouldEnforcePreconditionsWithoutMutation()
    {
        FixedTimeProvider clock = new(BaseTimestamp);
        WeaponCatalog weapons = CreateWeaponCatalog(clock);
        ShipClass corvette = CreateShipClass(speed: 10.0, hitboxRadius: 2.0);

        FleetId fleetAId = FleetId.Parse("00000000-0000-0000-0000-000000000001");
        FleetId fleetBId = FleetId.Parse("00000000-0000-0000-0000-000000000002");
        ShipId shipEdge = ShipId.Parse("00000000-0000-0000-0000-000000000101");
        ShipId shipMain = ShipId.Parse("00000000-0000-0000-0000-000000000102");
        ShipId shipEnemy = ShipId.Parse("00000000-0000-0000-0000-000000000201");

        FleetCompositionBuilder builderA = new();
        builderA
            .ForFleet(fleetAId, PlayerId.New())
            .WithinBounds(StandardArena)
            .AddShip(shipEdge, corvette, Vector2D.Create(196.0, 50.0).Value, DiscreteAngle.Create(0, 8).Value)
            .AddShip(shipMain, corvette, Vector2D.Create(50.0, 100.0).Value, DiscreteAngle.Create(0, 8).Value);
        FleetComposition compA = builderA.Build().Value;

        FleetComposition compB = BuildSingleShipFleet(
            fleetBId, PlayerId.New(), shipEnemy, corvette,
            Vector2D.Create(150.0, 150.0).Value, DiscreteAngle.Create(4, 8).Value);

        bool blockAllActions = false;
        int committedActions = 0;
        RuleId guardRuleId = RuleId.Create("guard-rule");

        RecordingRulePipeline pipeline = new(
            onBefore: ctx => blockAllActions
                ? ActionInterceptionDecision.Block(new DomainError("Rule.Blocked", "Action blocked by rule."), guardRuleId)
                : ActionInterceptionDecision.Allow(),
            onAfter: _ => committedActions++);

        DelegateBotCommandSource botA = new(ctx => ctx.TickNumber switch
        {
            1 =>
            [
                // 1. Out-of-bounds move for shipEdge
                MoveShipCommand.Create(shipEdge).Value,
                // 2. Unauthorized command targeting enemy ship directly
                MoveShipCommand.Create(shipEnemy).Value,
                // 3. Rogue custom command claiming shipMain but targeting enemy ship inside Execute
                new RogueEnemyTargetCommand(shipMain, shipEnemy),
                // 4. Invalid rotation steps via custom command
                new InvalidRotateCommand(shipMain),
                // 5. Unknown weapon & draft weapon
                LaunchMissileCommand.Create(shipMain, WeaponTypeId.Create("unknown")).Value,
                LaunchMissileCommand.Create(shipMain, DraftWeaponId).Value,
                // 6. Valid MacroBattleCommand: Rotate + Launch + Null + Launch (second launch hits cooldown!)
                MacroBattleCommand.Create(shipMain,
                [
                    RotateShipCommand.Create(shipMain, RotationDirection.CounterClockwise, 1).Value,
                    LaunchMissileCommand.Create(shipMain, LaserWeaponId).Value,
                    NullBattleCommand.Create(shipMain).Value,
                    LaunchMissileCommand.Create(shipMain, LaserWeaponId).Value,
                ]).Value,
            ],
            2 =>
            [
                // Cooldown of LaserWeapon is 1 -> tick 1 fired => nextReadyTick = 1 + 1 + 1 = 3 => tick 2 blocked by cooldown
                LaunchMissileCommand.Create(shipMain, LaserWeaponId).Value,
            ],
            3 =>
            [
                // All actions blocked by interceptor -> no position/heading/missile changes and zero commits
                MoveShipCommand.Create(shipMain).Value,
                RotateShipCommand.Create(shipMain, RotationDirection.Clockwise, 1).Value,
                LaunchMissileCommand.Create(shipMain, LaserWeaponId).Value,
            ],
            _ =>
            [
                // Cooldown expired & interceptor allows -> missile launches cleanly
                LaunchMissileCommand.Create(shipMain, LaserWeaponId).Value,
            ],
        });

        DelegateBotCommandSource botB = new(_ => Array.Empty<IBattleCommand>());

        BattleSession session = BattleSession.Create(
            CreateConfig(maxTicks: 10),
            new BattleFleetParticipant(compA, botA),
            new BattleFleetParticipant(compB, botB),
            weapons,
            clock,
            new BattleSessionPolicies { RulePipeline = pipeline });

        // Tick 1
        TickExecutionReport tick1 = session.StepTick().Value;
        Assert.Equal(2, committedActions); // Only Rotate + first LaunchMissile committed
        Assert.Contains(tick1.TickEvents.OfType<BattleCommandRejectedEvent>(), e => e.ErrorCode == "BattleSession.ShipOutOfBounds");
        Assert.Contains(tick1.TickEvents.OfType<BattleCommandRejectedEvent>(), e => e.ErrorCode == "BattleSession.UnauthorizedShipCommand" && e.ShipId == shipEnemy);
        Assert.Contains(tick1.TickEvents.OfType<BattleCommandRejectedEvent>(), e => e.ErrorCode == "DiscreteAngle.InvalidSteps");
        Assert.Contains(tick1.TickEvents.OfType<BattleCommandRejectedEvent>(), e => e.ErrorCode == "BattleSession.WeaponNotAvailable");
        Assert.Contains(tick1.TickEvents.OfType<BattleCommandRejectedEvent>(), e => e.ErrorCode == "BattleSession.WeaponOnCooldown");
        Assert.Single(session.ActiveMissiles);

        // Tick 2: cooldown still active
        TickExecutionReport tick2 = session.StepTick().Value;
        Assert.Equal(2, committedActions);
        Assert.Contains(tick2.TickEvents.OfType<BattleCommandRejectedEvent>(), e => e.ErrorCode == "BattleSession.WeaponOnCooldown");

        // Tick 3: interceptor blocks Move, Rotate, Launch before state mutation
        SpaceShip mainShip = session.Fleets[0].Ships[1];
        Vector2D posBeforeBlock = mainShip.Position;
        DiscreteAngle headingBeforeBlock = mainShip.Heading;
        blockAllActions = true;

        TickExecutionReport tick3 = session.StepTick().Value;
        Assert.Equal(posBeforeBlock, mainShip.Position);
        Assert.Equal(headingBeforeBlock, mainShip.Heading);
        Assert.Equal(2, committedActions);
        BattleCommandBlockedEvent[] blockedEvents = tick3.TickEvents.OfType<BattleCommandBlockedEvent>().ToArray();
        Assert.Equal(3, blockedEvents.Length);
        Assert.All(blockedEvents, e => Assert.Equal(guardRuleId, e.BlockedByRuleId));

        // Tick 4: interceptor allows -> Launch succeeds after cooldown
        blockAllActions = false;
        TickExecutionReport tick4 = session.StepTick().Value;
        Assert.Equal(3, committedActions);
        Assert.Contains(tick4.TickEvents, static e => e is MissileLaunchedEvent);
    }

    [Fact]
    public async Task StepTick_SymmetricMutualDestruction_ShouldAlwaysYieldDrawRegardlessOfRegistrationOrder_HS6()
    {
        FixedTimeProvider clock1 = new(BaseTimestamp);
        FixedTimeProvider clock2 = new(BaseTimestamp);
        WeaponCatalog weapons1 = CreateWeaponCatalog(clock1);
        WeaponCatalog weapons2 = CreateWeaponCatalog(clock2);

        // 1-shot lethal ships (hull=30, shield=10, laser damage=50)
        ShipClass glassCannon = CreateShipClass(maxHull: 30, maxShield: 10, speed: 5.0, hitboxRadius: 2.0);

        FleetId fleetAId = FleetId.Parse("00000000-0000-0000-0000-000000000001");
        FleetId fleetBId = FleetId.Parse("00000000-0000-0000-0000-000000000002");
        ShipId shipAId = ShipId.Parse("00000000-0000-0000-0000-000000000101");
        ShipId shipBId = ShipId.Parse("00000000-0000-0000-0000-000000000201");

        FleetComposition compA = BuildSingleShipFleet(
            fleetAId, PlayerId.Parse("00000000-0000-0000-0000-000000000011"), shipAId, glassCannon,
            Vector2D.Create(50.0, 100.0).Value, DiscreteAngle.Create(0, 8).Value);
        FleetComposition compB = BuildSingleShipFleet(
            fleetBId, PlayerId.Parse("00000000-0000-0000-0000-000000000012"), shipBId, glassCannon,
            Vector2D.Create(80.0, 100.0).Value, DiscreteAngle.Create(4, 8).Value);

        // Both ships launch lethal missiles at distance 30 with missile speed 40 -> simultaneous impact on tick 1
        DelegateBotCommandSource botA = new(_ => [LaunchMissileCommand.Create(shipAId, LaserWeaponId).Value]);
        DelegateBotCommandSource botB = new(_ => [LaunchMissileCommand.Create(shipBId, LaserWeaponId).Value]);

        BattleSession sessionAB = BattleSession.Create(
            CreateConfig(seed: 123), new BattleFleetParticipant(compA, botA), new BattleFleetParticipant(compB, botB), weapons1, clock1);
        BattleSession sessionBA = BattleSession.Create(
            CreateConfig(seed: 123), new BattleFleetParticipant(compB, botB), new BattleFleetParticipant(compA, botA), weapons2, clock2);

        TickExecutionReport reportAB = sessionAB.StepTick().Value;
        TickExecutionReport reportBA = sessionBA.StepTick().Value;

        Assert.Equal(BattleSessionStatus.Completed, reportAB.Status);
        Assert.Equal(BattleSessionStatus.Completed, reportBA.Status);
        Assert.Equal(VictoryEvaluationStatus.Draw, reportAB.Outcome.Status);
        Assert.Equal(VictoryDrawReason.MutualDestruction, reportAB.Outcome.DrawReason);
        Assert.Equal(reportAB.Outcome, reportBA.Outcome);

        Assert.NotNull(reportAB.CompletedEvent);
        Assert.Equal(BattleOutcome.Draw, reportAB.CompletedEvent.Outcome);
        Assert.Null(reportAB.CompletedEvent.WinnerId);
        Assert.Equal(2, reportAB.TickEvents.OfType<FleetDestroyedEvent>().Count());
        Assert.Single(reportAB.TickEvents.OfType<BattleSessionFinishedEvent>());

        // Subsequent StepTick / RunToCompletion fail cleanly
        Assert.Equal("BattleSession.NotRunning", sessionAB.StepTick().Error!.Code);
        Assert.Equal("BattleSession.NotRunning", sessionAB.RunToCompletion().Error!.Code);

        // Publish integration event
        RecordingPublisher publisher = new();
        DomainResult publishResult = await sessionAB.PublishCompletionAsync(publisher);
        Assert.True(publishResult.IsSuccess);
        BattleSessionCompletedEvent published = Assert.IsType<BattleSessionCompletedEvent>(Assert.Single(publisher.PublishedEvents));
        Assert.Equal(BattleOutcome.Draw, published.Outcome);
    }

    [Fact]
    public void StepTick_HighSpeedMissileHittingNearerEnemyBeforeExitingBoundsAndCombinedDamage_ShouldResolveCorrectly_HS7()
    {
        FixedTimeProvider clock = new(BaseTimestamp);
        WeaponCatalog weapons = CreateWeaponCatalog(clock);
        ShipClass cruiser = CreateShipClass(maxHull: 100, maxShield: 20, speed: 5.0, hitboxRadius: 2.0);

        FleetId fleetAId = FleetId.Parse("00000000-0000-0000-0000-000000000001");
        FleetId fleetBId = FleetId.Parse("00000000-0000-0000-0000-000000000002");

        ShipId shooter1 = ShipId.Parse("00000000-0000-0000-0000-000000000101");
        ShipId shooter2 = ShipId.Parse("00000000-0000-0000-0000-000000000102");
        ShipId farEnemyLowerId = ShipId.Parse("00000000-0000-0000-0000-000000000201");
        ShipId nearEnemyHigherId = ShipId.Parse("00000000-0000-0000-0000-000000000202");
        ShipId offAxisEnemy = ShipId.Parse("00000000-0000-0000-0000-000000000203");

        // Both shooters fire FastTorpedo (speed 500, damage 60) along y=100;
        // missile endpoints are at x > 500 (OUTSIDE arena width 200), yet CCD catches the nearer ship first!
        // Note: farEnemyLowerId is at x=180 (smaller ShipId, hits later) and nearEnemyHigherId is at x=120 (larger ShipId, hits earlier!)
        FleetCompositionBuilder builderA = new();
        builderA
            .ForFleet(fleetAId, PlayerId.New())
            .WithinBounds(StandardArena)
            .AddShip(shooter1, cruiser, Vector2D.Create(10.0, 100.0).Value, DiscreteAngle.Create(0, 8).Value)
            .AddShip(shooter2, cruiser, Vector2D.Create(25.0, 100.0).Value, DiscreteAngle.Create(0, 8).Value);
        FleetComposition compA = builderA.Build().Value;

        FleetCompositionBuilder builderB = new();
        builderB
            .ForFleet(fleetBId, PlayerId.New())
            .WithinBounds(StandardArena)
            .AddShip(farEnemyLowerId, cruiser, Vector2D.Create(180.0, 100.0).Value, DiscreteAngle.Create(4, 8).Value)
            .AddShip(nearEnemyHigherId, cruiser, Vector2D.Create(120.0, 100.0).Value, DiscreteAngle.Create(4, 8).Value)
            .AddShip(offAxisEnemy, cruiser, Vector2D.Create(120.0, 180.0).Value, DiscreteAngle.Create(4, 8).Value);
        FleetComposition compB = builderB.Build().Value;

        DelegateBotCommandSource botA = new(ctx => ctx.TickNumber switch
        {
            1 =>
            [
                LaunchMissileCommand.Create(shooter1, FastTorpedoWeaponId).Value,
                LaunchMissileCommand.Create(shooter2, FastTorpedoWeaponId).Value,
            ],
            // Tick 2: shooter1 fires north out of bounds (misses everyone)
            2 => [RotateShipCommand.Create(shooter1, RotationDirection.CounterClockwise, 2).Value],
            3 => [LaunchMissileCommand.Create(shooter1, FastTorpedoWeaponId).Value],
            _ => [],
        });

        DelegateBotCommandSource botB = new(ctx => ctx.TickNumber == 2
            // Try issuing move, rotate and launch commands to nearEnemyHigherId which was destroyed on tick 1
            ?
            [
                MoveShipCommand.Create(nearEnemyHigherId).Value,
                RotateShipCommand.Create(nearEnemyHigherId, RotationDirection.Clockwise, 1).Value,
                LaunchMissileCommand.Create(nearEnemyHigherId, LaserWeaponId).Value,
            ]
            : []);

        BattleSession session = BattleSession.Create(
            CreateConfig(maxTicks: 10),
            new BattleFleetParticipant(compA, botA),
            new BattleFleetParticipant(compB, botB),
            weapons,
            clock);

        // Tick 1: Both missiles hit nearEnemyHigherId (60 + 60 = 120 raw dmg => destroys 20 shield + 100 hull!)
        TickExecutionReport tick1 = session.StepTick().Value;
        Assert.Equal(BattleSessionStatus.Running, tick1.Status);
        Assert.Empty(session.ActiveMissiles);

        SpaceShip nearShip = session.Fleets[1].Ships.Single(s => s.Id == nearEnemyHigherId);
        SpaceShip farShip = session.Fleets[1].Ships.Single(s => s.Id == farEnemyLowerId);
        Assert.False(nearShip.IsAlive);
        Assert.True(farShip.IsAlive);
        Assert.Equal(100, farShip.Hull.Current);
        Assert.Equal(2, tick1.TickEvents.OfType<DirectHitRecordedEvent>().Count());
        Assert.All(tick1.TickEvents.OfType<MissileDeactivatedEvent>(),
            e => Assert.Equal(MissileDeactivationReason.HitTarget, e.Reason));

        // Tick 2: destroyed ship cannot move, rotate, or launch (also checks dead ship skipped in CCD and trajectories)
        TickExecutionReport tick2 = session.StepTick().Value;
        Assert.Equal(3, tick2.TickEvents.OfType<BattleCommandRejectedEvent>()
            .Count(e => e.ShipId == nearEnemyHigherId && e.ErrorCode == "SpaceShip.Destroyed"));

        // Tick 3: fast missile misses everyone (including dead ship) and exits bounds -> OutOfBounds deactivation
        TickExecutionReport tick3 = session.StepTick().Value;
        Assert.Empty(session.ActiveMissiles);
        MissileDeactivatedEvent oobEvent = Assert.Single(tick3.TickEvents.OfType<MissileDeactivatedEvent>());
        Assert.Equal(MissileDeactivationReason.OutOfBounds, oobEvent.Reason);
    }

    [Fact]
    public async Task RunToCompletion_VictoryAndTickLimitDraw_ShouldGenerateCompletedEvents()
    {
        FixedTimeProvider clock = new(BaseTimestamp);
        WeaponCatalog weapons = CreateWeaponCatalog(clock);
        ShipClass fragile = CreateShipClass(maxHull: 40, maxShield: 0, speed: 5.0, hitboxRadius: 2.0);

        FleetId fleetAId = FleetId.Parse("00000000-0000-0000-0000-000000000001");
        FleetId fleetBId = FleetId.Parse("00000000-0000-0000-0000-000000000002");
        PlayerId playerA = PlayerId.Parse("00000000-0000-0000-0000-000000000011");
        PlayerId playerB = PlayerId.Parse("00000000-0000-0000-0000-000000000012");
        ShipId shipA = ShipId.New();
        ShipId shipB = ShipId.New();

        FleetComposition compA = BuildSingleShipFleet(
            fleetAId, playerA, shipA, fragile, Vector2D.Create(20.0, 100.0).Value, DiscreteAngle.Create(0, 8).Value);
        FleetComposition compB = BuildSingleShipFleet(
            fleetBId, playerB, shipB, fragile, Vector2D.Create(100.0, 100.0).Value, DiscreteAngle.Create(4, 8).Value);

        // Scenario 1: Victory on tick 2 (laser speed 40 -> tick 1 at x=60, tick 2 hits x=100)
        BattleSession victorySession = BattleSession.Create(
            CreateConfig(maxTicks: 10),
            new BattleFleetParticipant(compA, new DelegateBotCommandSource(ctx =>
                ctx.TickNumber == 1 ? [LaunchMissileCommand.Create(shipA, LaserWeaponId).Value] : [])),
            new BattleFleetParticipant(compB, new DelegateBotCommandSource(_ => [])),
            weapons,
            clock);

        IReadOnlyList<TickExecutionReport> victoryReports = victorySession.RunToCompletion().Value;
        Assert.Equal(2, victoryReports.Count);
        Assert.Single(victoryReports[0].RadarSnapshot.ActiveMissiles); // In-flight missile on tick 1
        Assert.Equal(BattleSessionStatus.Completed, victorySession.Status);
        Assert.Equal(VictoryEvaluationStatus.Victory, victorySession.Outcome.Status);
        Assert.Equal(playerA, victorySession.CompletedEvent!.WinnerId);
        Assert.Equal(BattleOutcome.Victory, victorySession.CompletedEvent.Outcome);

        RecordingPublisher publisher = new();
        Assert.True((await victorySession.PublishCompletionAsync(publisher)).IsSuccess);
        Assert.Single(publisher.PublishedEvents);

        // Scenario 2: Draw by TickLimitReached
        BattleSession drawSession = BattleSession.Create(
            CreateConfig(maxTicks: 3),
            new BattleFleetParticipant(compA, new DelegateBotCommandSource(_ => [])),
            new BattleFleetParticipant(compB, new DelegateBotCommandSource(_ => [])),
            weapons,
            clock);

        IReadOnlyList<TickExecutionReport> drawReports = drawSession.RunToCompletion().Value;
        Assert.Equal(3, drawReports.Count);
        Assert.Equal(VictoryEvaluationStatus.Draw, drawSession.Outcome.Status);
        Assert.Equal(VictoryDrawReason.TickLimitReached, drawSession.Outcome.DrawReason);
        Assert.Equal(BattleOutcome.Draw, drawSession.CompletedEvent!.Outcome);
    }

    [Fact]
    public void TickPhaseContext_HooksForDamageMissileInterceptionAndEvents_ShouldEnforcePhaseGuards()
    {
        FixedTimeProvider clock = new(BaseTimestamp);
        WeaponCatalog weapons = CreateWeaponCatalog(clock);
        ShipClass corvette = CreateShipClass(maxHull: 50, maxShield: 0, speed: 5.0, hitboxRadius: 2.0);

        FleetId fleetAId = FleetId.Parse("00000000-0000-0000-0000-000000000001");
        FleetId fleetBId = FleetId.Parse("00000000-0000-0000-0000-000000000002");
        ShipId shipA1 = ShipId.Parse("00000000-0000-0000-0000-000000000101");
        ShipId shipA2 = ShipId.Parse("00000000-0000-0000-0000-000000000102");
        ShipId shipB1 = ShipId.Parse("00000000-0000-0000-0000-000000000201");

        FleetCompositionBuilder builderA = new();
        builderA
            .ForFleet(fleetAId, PlayerId.New())
            .WithinBounds(StandardArena)
            .AddShip(shipA1, corvette, Vector2D.Create(20.0, 50.0).Value, DiscreteAngle.Create(0, 8).Value)
            .AddShip(shipA2, corvette, Vector2D.Create(20.0, 150.0).Value, DiscreteAngle.Create(0, 8).Value);
        FleetComposition compA = builderA.Build().Value;

        FleetComposition compB = BuildSingleShipFleet(
            fleetBId, PlayerId.New(), shipB1, corvette,
            Vector2D.Create(180.0, 50.0).Value, DiscreteAngle.Create(4, 8).Value);

        List<TickPhase> observedPhases = [];
        List<string> phaseErrors = [];

        RecordingRulePipeline pipeline = new(onPhase: ctx =>
        {
            observedPhases.Add(ctx.Phase);
            Assert.NotEqual(default, ctx.SessionId);
            Assert.True(ctx.TickNumber >= 1);
            Assert.Equal(StandardArena, ctx.SectorBounds);
            Assert.Equal(BaseTimestamp, ctx.OccurredAtUtc);
            Assert.NotNull(ctx.RandomSource);
            Assert.NotNull(ctx.CollisionDetector);
            Assert.Equal(2, ctx.Fleets.Count);

            if (ctx.Phase == TickPhase.TickStart)
            {
                phaseErrors.Add(ctx.QueueShipDamage(shipA1, 10).Error!.Code);
                phaseErrors.Add(ctx.DeactivateMissile(MissileId.New(), MissileDeactivationReason.HitTarget).Error!.Code);
                Assert.Throws<ArgumentNullException>(() => ctx.RecordDomainEvent(null!));
                ctx.RecordDomainEvent(new TestHookEvent(Guid.NewGuid(), ctx.OccurredAtUtc, ctx.TickNumber, ctx.Phase));
            }
            else if (ctx.Phase == TickPhase.CollisionResolution)
            {
                if (ctx.TickNumber == 1)
                {
                    Assert.Equal(3, ctx.ShipTrajectories.Count);
                    Assert.Single(ctx.MissileTrajectories);

                    // Invalid damage & ship errors
                    phaseErrors.Add(ctx.QueueShipDamage(shipA1, 0).Error!.Code);
                    phaseErrors.Add(ctx.QueueShipDamage(ShipId.New(), 10).Error!.Code);

                    // Destroy shipA2 via plugin damage (tests batched damage from plugin)
                    Assert.True(ctx.QueueShipDamage(shipA2, 50).IsSuccess);

                    // Intercept active missile (like meteorite hitting missile!)
                    MissileId activeMissileId = ctx.MissileTrajectories[0].MissileId;
                    phaseErrors.Add(ctx.DeactivateMissile(MissileId.New(), MissileDeactivationReason.HitTarget).Error!.Code);
                    phaseErrors.Add(ctx.DeactivateMissile(activeMissileId, (MissileDeactivationReason)999).Error!.Code);
                    Assert.True(ctx.DeactivateMissile(activeMissileId, MissileDeactivationReason.HitTarget).IsSuccess);
                    // Second deactivation fails because missile is already inactive
                    phaseErrors.Add(ctx.DeactivateMissile(activeMissileId, MissileDeactivationReason.HitTarget).Error!.Code);
                }
                else if (ctx.TickNumber == 2)
                {
                    // ShipA2 was destroyed on tick 1 -> QueueShipDamage rejects destroyed ship
                    phaseErrors.Add(ctx.QueueShipDamage(shipA2, 10).Error!.Code);
                }
            }
        });

        BattleSession session = BattleSession.Create(
            CreateConfig(maxTicks: 5),
            new BattleFleetParticipant(compA, new DelegateBotCommandSource(ctx =>
                ctx.TickNumber == 1 ? [LaunchMissileCommand.Create(shipA1, LaserWeaponId).Value] : [])),
            new BattleFleetParticipant(compB, new DelegateBotCommandSource(_ => [])),
            weapons,
            clock,
            new BattleSessionPolicies { RulePipeline = pipeline });

        TickExecutionReport tick1 = session.StepTick().Value;
        Assert.Equal([TickPhase.TickStart, TickPhase.EnvironmentMovement, TickPhase.CollisionResolution, TickPhase.TickEnd], observedPhases);
        Assert.Empty(session.ActiveMissiles); // Intercepted by plugin hook
        Assert.False(session.Fleets[0].Ships.Single(s => s.Id == shipA2).IsAlive);
        Assert.Contains(tick1.TickEvents, static e => e is TestHookEvent);

        _ = session.StepTick().Value;

        Assert.Contains("TickPhase.DamageNotAllowedInPhase", phaseErrors);
        Assert.Contains("TickPhase.MissileDeactivationNotAllowedInPhase", phaseErrors);
        Assert.Contains("TickPhase.InvalidDamage", phaseErrors);
        Assert.Contains("TickPhase.ShipNotAvailable", phaseErrors);
        Assert.Contains("TickPhase.MissileNotAvailable", phaseErrors);
        Assert.Contains("Missile.InvalidDeactivationReason", phaseErrors);
    }

    [Fact]
    public void StepTick_MissileAlreadyDetonatedOnShip_ShouldBeExcludedFromCollisionResolutionTrajectories()
    {
        FixedTimeProvider clock = new(BaseTimestamp);
        WeaponCatalog weapons = CreateWeaponCatalog(clock);
        ShipClass corvette = CreateShipClass(maxHull: 100, maxShield: 50, speed: 5.0, hitboxRadius: 2.0);

        FleetId fleetAId = FleetId.Parse("00000000-0000-0000-0000-000000000001");
        FleetId fleetBId = FleetId.Parse("00000000-0000-0000-0000-000000000002");
        ShipId shipA = ShipId.New();
        ShipId shipB = ShipId.New();

        FleetComposition compA = BuildSingleShipFleet(
            fleetAId, PlayerId.New(), shipA, corvette, Vector2D.Create(50.0, 100.0).Value, DiscreteAngle.Create(0, 8).Value);
        FleetComposition compB = BuildSingleShipFleet(
            fleetBId, PlayerId.New(), shipB, corvette, Vector2D.Create(70.0, 100.0).Value, DiscreteAngle.Create(4, 8).Value);

        int envMovementMissiles = -1;
        int collisionResolutionMissiles = -1;
        bool scheduledImpactExposed = false;

        RecordingRulePipeline pipeline = new(onPhase: ctx =>
        {
            if (ctx.Phase == TickPhase.EnvironmentMovement)
            {
                envMovementMissiles = ctx.MissileTrajectories.Count;
            }
            else if (ctx.Phase == TickPhase.CollisionResolution)
            {
                collisionResolutionMissiles = ctx.MissileTrajectories.Count;
                if (ctx.MissileTrajectories.Count == 1)
                {
                    scheduledImpactExposed = ctx.TryGetScheduledMissileImpactTime(
                        ctx.MissileTrajectories[0].MissileId,
                        out double toi) && toi >= 0.0 && toi <= 1.0;
                }
            }
        });

        BattleSession session = BattleSession.Create(
            CreateConfig(maxTicks: 5),
            new BattleFleetParticipant(compA, new DelegateBotCommandSource(_ =>
                [LaunchMissileCommand.Create(shipA, LaserWeaponId).Value])),
            new BattleFleetParticipant(compB, new DelegateBotCommandSource(_ => [])),
            weapons,
            clock,
            new BattleSessionPolicies { RulePipeline = pipeline });

        TickExecutionReport tick = session.StepTick().Value;

        Assert.Equal(1, envMovementMissiles);
        Assert.Equal(1, collisionResolutionMissiles);
        Assert.True(scheduledImpactExposed);
        Assert.Contains(tick.TickEvents, static e => e is DirectHitRecordedEvent);
    }

    [Fact]
    public void SessionDomainEventsAndReadModels_ShouldExposeCompleteMetadata()
    {
        FixedTimeProvider clock = new(BaseTimestamp);
        WeaponCatalog weapons = CreateWeaponCatalog(clock);
        ShipClass fragile = CreateShipClass(maxHull: 40, maxShield: 0, speed: 5.0, hitboxRadius: 2.0);

        FleetId fleetAId = FleetId.Parse("00000000-0000-0000-0000-000000000001");
        FleetId fleetBId = FleetId.Parse("00000000-0000-0000-0000-000000000002");
        PlayerId playerA = PlayerId.Parse("00000000-0000-0000-0000-000000000011");
        PlayerId playerB = PlayerId.Parse("00000000-0000-0000-0000-000000000012");
        ShipId shipA = ShipId.New();
        ShipId shipB = ShipId.New();

        FleetComposition compA = BuildSingleShipFleet(
            fleetAId, playerA, shipA, fragile, Vector2D.Create(50.0, 100.0).Value, DiscreteAngle.Create(0, 8).Value);
        FleetComposition compB = BuildSingleShipFleet(
            fleetBId, playerB, shipB, fragile, Vector2D.Create(70.0, 100.0).Value, DiscreteAngle.Create(4, 8).Value);

        BattleSessionConfig config = CreateConfig(maxTicks: 5, seed: 314);
        RuleId blockRuleId = RuleId.Create("move-block");

        RecordingRulePipeline pipeline = new(onBefore: ctx =>
            ctx.ActionType == MoveShipCommand.CanonicalType
                ? ActionInterceptionDecision.Block(new DomainError("Fuel.Empty", "No fuel."), blockRuleId)
                : ActionInterceptionDecision.Allow());

        BattleSession session = BattleSession.Create(
            config,
            new BattleFleetParticipant(compA, new DelegateBotCommandSource(_ =>
            [
                MoveShipCommand.Create(shipA).Value,
                LaunchMissileCommand.Create(shipA, DraftWeaponId).Value,
                LaunchMissileCommand.Create(shipA, LaserWeaponId).Value,
            ])),
            new BattleFleetParticipant(compB, new DelegateBotCommandSource(_ => [])),
            weapons,
            clock,
            new BattleSessionPolicies { RulePipeline = pipeline });

        BattleSessionInitializedEvent initEvent = Assert.IsType<BattleSessionInitializedEvent>(session.DomainEvents[0]);
        Assert.NotEqual(Guid.Empty, initEvent.EventId);
        Assert.Equal(BaseTimestamp, initEvent.OccurredAtUtc);
        Assert.Equal(config.SessionId, initEvent.SessionId);
        Assert.Equal(config.SeasonId, initEvent.SeasonId);
        Assert.Equal(playerA, initEvent.FirstPlayerId);
        Assert.Equal(playerB, initEvent.SecondPlayerId);
        Assert.Equal(5, initEvent.MaxTicks);
        Assert.Equal(314, initEvent.Seed);
        Assert.True(initEvent.IsRated);

        TickExecutionReport report = session.StepTick().Value;
        Assert.Equal(config.SessionId, report.SessionId);
        Assert.Equal(config.SessionId, report.RadarSnapshot.SessionId);
        Assert.Equal(StandardArena, report.RadarSnapshot.SectorBounds);

        FleetTelemetrySnapshot fleetSnapA = report.RadarSnapshot.Fleets[0];
        Assert.Equal(fleetAId, fleetSnapA.FleetId);
        Assert.Equal(playerA, fleetSnapA.PlayerId);
        Assert.Equal(1, fleetSnapA.AliveShipCount);
        Assert.Equal(1, fleetSnapA.TotalShipCount);
        Assert.False(fleetSnapA.IsDestroyed);
        Assert.Single(fleetSnapA.Ships);

        BattleTickIncrementedEvent tickEvent = Assert.Single(report.TickEvents.OfType<BattleTickIncrementedEvent>());
        Assert.NotEqual(Guid.Empty, tickEvent.EventId);
        Assert.Equal(BaseTimestamp, tickEvent.OccurredAtUtc);
        Assert.Equal(config.SessionId, tickEvent.SessionId);
        Assert.Equal(1, tickEvent.TickNumber);

        BattleCommandBlockedEvent blockedEvent = Assert.Single(report.TickEvents.OfType<BattleCommandBlockedEvent>());
        Assert.NotEqual(Guid.Empty, blockedEvent.EventId);
        Assert.Equal(BaseTimestamp, blockedEvent.OccurredAtUtc);
        Assert.Equal(config.SessionId, blockedEvent.SessionId);
        Assert.Equal(1, blockedEvent.TickNumber);
        Assert.Equal(fleetAId, blockedEvent.FleetId);
        Assert.Equal(shipA, blockedEvent.ShipId);
        Assert.Equal(MoveShipCommand.CanonicalType, blockedEvent.ActionType);
        Assert.Equal(blockRuleId, blockedEvent.BlockedByRuleId);
        Assert.Equal("Fuel.Empty", blockedEvent.ErrorCode);
        Assert.Equal("No fuel.", blockedEvent.Reason);

        BattleCommandRejectedEvent rejectedEvent = Assert.Single(report.TickEvents.OfType<BattleCommandRejectedEvent>());
        Assert.NotEqual(Guid.Empty, rejectedEvent.EventId);
        Assert.Equal(BaseTimestamp, rejectedEvent.OccurredAtUtc);
        Assert.Equal(config.SessionId, rejectedEvent.SessionId);
        Assert.Equal(1, rejectedEvent.TickNumber);
        Assert.Equal(fleetAId, rejectedEvent.FleetId);
        Assert.Equal(shipA, rejectedEvent.ShipId);
        Assert.Equal(LaunchMissileCommand.CanonicalType, rejectedEvent.ActionType);
        Assert.Equal("BattleSession.WeaponNotAvailable", rejectedEvent.ErrorCode);
        Assert.NotEmpty(rejectedEvent.Reason);

        BattleSessionFinishedEvent finishedEvent = Assert.Single(report.TickEvents.OfType<BattleSessionFinishedEvent>());
        Assert.NotEqual(Guid.Empty, finishedEvent.EventId);
        Assert.Equal(BaseTimestamp, finishedEvent.OccurredAtUtc);
        Assert.Equal(config.SessionId, finishedEvent.SessionId);
        Assert.Equal(1, finishedEvent.TotalTicks);
        Assert.Equal(VictoryEvaluationStatus.Victory, finishedEvent.Outcome.Status);

        BattleSession cancelled = BattleSession.CreateCancelled(
            config, new DomainError("Readiness.Error", "Bad setup."), clock);
        BattleSessionCancelledEvent cancelledEvent = Assert.IsType<BattleSessionCancelledEvent>(cancelled.DomainEvents[0]);
        Assert.NotEqual(Guid.Empty, cancelledEvent.EventId);
        Assert.Equal(BaseTimestamp, cancelledEvent.OccurredAtUtc);
        Assert.Equal(config.SessionId, cancelledEvent.SessionId);
        Assert.Equal("Readiness.Error", cancelledEvent.ErrorCode);
        Assert.Equal("Bad setup.", cancelledEvent.Reason);
    }

    [Fact]
    public void SessionConfigSnapshotsEventsOverflowAndEncapsulation_ShouldEnforceAllInvariants()
    {
        JsonSerializerOptions options = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault };
        FixedTimeProvider clock = new(BaseTimestamp);

        // 1. BattleSessionConfig JSON round-trip (including default values Seed=0, IsRated=false under WhenWritingDefault)
        BattleSessionConfig config = BattleSessionConfig.Create(
            SessionId.New(), SeasonId.Create("s-2026"), StandardArena, maxTicks: 10, seed: 0, isRated: false).Value;
        Assert.Equal(config, JsonSerializer.Deserialize<BattleSessionConfig>(
            JsonSerializer.Serialize(config, options), options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<BattleSessionConfig>(
            $"{{\"SessionId\":\"{config.SessionId}\",\"SeasonId\":\"s-2026\",\"SectorBounds\":{{\"MinX\":0,\"MinY\":0,\"MaxX\":10,\"MaxY\":10}},\"MaxTicks\":0,\"Seed\":0,\"IsRated\":false}}",
            options));

        // 2. Huge SectorBounds default sensor policy diagonal clamp + ReadOnlyCollection encapsulation
        SectorBounds hugeBounds = SectorBounds.Create(0.0, 1.5e308, 0.0, 1.5e308).Value;
        BattleSessionConfig hugeConfig = BattleSessionConfig.Create(
            SessionId.New(), SeasonId.Create("s-huge"), hugeBounds, maxTicks: 5, seed: 1).Value;
        BattleSession hugeCancelled = BattleSession.CreateCancelled(hugeConfig, new DomainError("E", "M"), clock);
        Assert.IsType<ReadOnlyCollection<FleetAggregate>>(hugeCancelled.Fleets);
        Assert.IsType<ReadOnlyCollection<MissileEntity>>(hugeCancelled.ActiveMissiles);
        Assert.IsType<ReadOnlyCollection<IDomainEvent>>(hugeCancelled.DomainEvents);

        // 3. Pending damage overflow clamp (int.MaxValue + 50 -> int.MaxValue, never negative) and large weapon cooldown overflow
        WeaponCatalog weapons = new(clock);
        WeaponTypeId maxCooldownWeaponId = WeaponTypeId.Create("heavy-rail");
        WeaponType maxCooldownWeapon = WeaponType.Create(
            maxCooldownWeaponId, "Heavy Rail", damage: 50, missileSpeed: 20.0, blastRadius: 1.0, cooldownTicks: int.MaxValue).Value;
        _ = weapons.RegisterAndPublish(maxCooldownWeapon);

        ShipClass corvette = CreateShipClass(maxHull: 100, maxShield: 50, speed: 5.0, hitboxRadius: 2.0);
        FleetId fleetAId = FleetId.Parse("00000000-0000-0000-0000-000000000001");
        FleetId fleetBId = FleetId.Parse("00000000-0000-0000-0000-000000000002");
        PlayerId playerA = PlayerId.New();
        PlayerId playerB = PlayerId.New();
        ShipId shipA = ShipId.New();
        ShipId shipB = ShipId.New();

        FleetComposition compA = BuildSingleShipFleet(
            fleetAId, playerA, shipA, corvette, Vector2D.Create(20.0, 100.0).Value, DiscreteAngle.Create(0, 8).Value);
        FleetComposition compB = BuildSingleShipFleet(
            fleetBId, playerB, shipB, corvette, Vector2D.Create(160.0, 100.0).Value, DiscreteAngle.Create(4, 8).Value);

        RecordingRulePipeline overflowPipeline = new(onPhase: ctx =>
        {
            if (ctx.Phase == TickPhase.CollisionResolution && ctx.TickNumber == 1)
            {
                Assert.True(ctx.QueueShipDamage(shipB, int.MaxValue).IsSuccess);
                Assert.True(ctx.QueueShipDamage(shipB, 100).IsSuccess);
            }
        });

        BattleSession session = BattleSession.Create(
            CreateConfig(maxTicks: 5),
            new BattleFleetParticipant(compA, new DelegateBotCommandSource(_ =>
                [LaunchMissileCommand.Create(shipA, maxCooldownWeaponId).Value])),
            new BattleFleetParticipant(compB, new DelegateBotCommandSource(_ => [])),
            weapons,
            clock,
            new BattleSessionPolicies { RulePipeline = overflowPipeline });

        Assert.IsType<ReadOnlyCollection<FleetAggregate>>(session.Fleets);
        Assert.IsType<ReadOnlyCollection<MissileEntity>>(session.ActiveMissiles);
        Assert.IsType<ReadOnlyCollection<IDomainEvent>>(session.DomainEvents);

        TickExecutionReport tick1 = session.StepTick().Value;
        Assert.False(session.Fleets[1].Ships[0].IsAlive);
        Assert.Equal(BattleSessionStatus.Completed, tick1.Status);
        Assert.IsType<ReadOnlyCollection<IDomainEvent>>(tick1.TickEvents);

        // Verify huge weapon cooldown does not wrap negative on tick 2
        BattleSession cooldownSession = BattleSession.Create(
            CreateConfig(maxTicks: 5),
            new BattleFleetParticipant(compA, new DelegateBotCommandSource(_ =>
                [LaunchMissileCommand.Create(shipA, maxCooldownWeaponId).Value])),
            new BattleFleetParticipant(compB, new DelegateBotCommandSource(_ => [])),
            weapons,
            clock);
        _ = cooldownSession.StepTick().Value;
        TickExecutionReport cdTick2 = cooldownSession.StepTick().Value;
        Assert.Contains(cdTick2.TickEvents.OfType<BattleCommandRejectedEvent>(),
            static e => e.ErrorCode == "BattleSession.WeaponOnCooldown");

        // 4. SectorRadarSnapshot JSON round-trip & Read Model constructor validation
        SectorRadarSnapshot radar = cooldownSession.CaptureRadarSnapshot();
        SectorRadarSnapshot roundTrippedRadar = JsonSerializer.Deserialize<SectorRadarSnapshot>(
            JsonSerializer.Serialize(radar, options), options)!;
        Assert.Equal(radar.SessionId, roundTrippedRadar.SessionId);
        Assert.Equal(radar.TickNumber, roundTrippedRadar.TickNumber);
        Assert.Equal(radar.Status, roundTrippedRadar.Status);
        Assert.Equal(2, roundTrippedRadar.Fleets.Count);

        FleetVisibilitySnapshot vis = radar.Fleets[0].Visibility;
        Assert.Throws<ArgumentException>(() => new FleetTelemetrySnapshot(default, playerA, 0, 1, false, [], vis));
        Assert.Throws<ArgumentException>(() => new FleetTelemetrySnapshot(fleetAId, default, 0, 1, false, [], vis));
        Assert.Throws<ArgumentOutOfRangeException>(() => new FleetTelemetrySnapshot(fleetAId, playerA, -1, 1, false, [], vis));
        Assert.Throws<ArgumentOutOfRangeException>(() => new FleetTelemetrySnapshot(fleetAId, playerA, 2, 1, false, [], vis));
        Assert.Throws<ArgumentNullException>(() => new FleetTelemetrySnapshot(fleetAId, playerA, 0, 1, false, [], null!));
        Assert.Throws<ArgumentNullException>(() => new FleetTelemetrySnapshot(fleetAId, playerA, 0, 1, false, null!, vis));
        Assert.Throws<ArgumentException>(() => new FleetTelemetrySnapshot(fleetAId, playerA, 0, 1, false, [null!], vis));

        BattleOutcomeEvaluation inProgress = BattleOutcomeEvaluation.InProgress();
        Assert.Throws<ArgumentException>(() => new SectorRadarSnapshot(default, 0, BattleSessionStatus.Running, StandardArena, [], [], inProgress));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SectorRadarSnapshot(config.SessionId, -1, BattleSessionStatus.Running, StandardArena, [], [], inProgress));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SectorRadarSnapshot(config.SessionId, 0, (BattleSessionStatus)99, StandardArena, [], [], inProgress));
        Assert.Throws<ArgumentException>(() => new SectorRadarSnapshot(config.SessionId, 0, BattleSessionStatus.Running, default, [], [], inProgress));
        Assert.Throws<ArgumentNullException>(() => new SectorRadarSnapshot(config.SessionId, 0, BattleSessionStatus.Running, StandardArena, [], [], null!));
        Assert.Throws<ArgumentNullException>(() => new SectorRadarSnapshot(config.SessionId, 0, BattleSessionStatus.Running, StandardArena, null!, [], inProgress));
        Assert.Throws<ArgumentException>(() => new SectorRadarSnapshot(config.SessionId, 0, BattleSessionStatus.Running, StandardArena, [null!], [], inProgress));
        Assert.Throws<ArgumentNullException>(() => new SectorRadarSnapshot(config.SessionId, 0, BattleSessionStatus.Running, StandardArena, [], null!, inProgress));
        Assert.Throws<ArgumentException>(() => new SectorRadarSnapshot(config.SessionId, 0, BattleSessionStatus.Running, StandardArena, [], [null!], inProgress));

        Assert.Throws<ArgumentException>(() => new TickExecutionReport(default, 0, BattleSessionStatus.Running, inProgress, radar, [], null));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TickExecutionReport(config.SessionId, -1, BattleSessionStatus.Running, inProgress, radar, [], null));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TickExecutionReport(config.SessionId, 0, (BattleSessionStatus)99, inProgress, radar, [], null));
        Assert.Throws<ArgumentNullException>(() => new TickExecutionReport(config.SessionId, 0, BattleSessionStatus.Running, null!, radar, [], null));
        Assert.Throws<ArgumentNullException>(() => new TickExecutionReport(config.SessionId, 0, BattleSessionStatus.Running, inProgress, null!, [], null));
        Assert.Throws<ArgumentNullException>(() => new TickExecutionReport(config.SessionId, 0, BattleSessionStatus.Running, inProgress, radar, null!, null));
        Assert.Throws<ArgumentException>(() => new TickExecutionReport(config.SessionId, 0, BattleSessionStatus.Running, inProgress, radar, [null!], null));

        // 5. All 6 session domain events: UTC normalization, JSON round-trip, invariant validation
        Guid eventId = Guid.NewGuid();
        DateTimeOffset offsetTime = new(2026, 12, 9, 13, 0, 0, TimeSpan.FromHours(3));
        RuleId ruleId = RuleId.Create("fuel");

        BattleSessionInitializedEvent initEvt = new(eventId, offsetTime, config.SessionId, config.SeasonId, fleetAId, playerA, fleetBId, playerB, 10, 0, false);
        Assert.Equal(TimeSpan.Zero, initEvt.OccurredAtUtc.Offset);
        Assert.Equal(initEvt, JsonSerializer.Deserialize<BattleSessionInitializedEvent>(JsonSerializer.Serialize(initEvt, options), options));
        Assert.Throws<ArgumentException>(() => new BattleSessionInitializedEvent(Guid.Empty, offsetTime, config.SessionId, config.SeasonId, fleetAId, playerA, fleetBId, playerB, 10, 0, false));
        Assert.Throws<ArgumentException>(() => new BattleSessionInitializedEvent(eventId, default, config.SessionId, config.SeasonId, fleetAId, playerA, fleetBId, playerB, 10, 0, false));
        Assert.Throws<ArgumentException>(() => new BattleSessionInitializedEvent(eventId, offsetTime, default, config.SeasonId, fleetAId, playerA, fleetBId, playerB, 10, 0, false));
        Assert.Throws<ArgumentException>(() => new BattleSessionInitializedEvent(eventId, offsetTime, config.SessionId, default, fleetAId, playerA, fleetBId, playerB, 10, 0, false));
        Assert.Throws<ArgumentException>(() => new BattleSessionInitializedEvent(eventId, offsetTime, config.SessionId, config.SeasonId, default, playerA, fleetBId, playerB, 10, 0, false));
        Assert.Throws<ArgumentException>(() => new BattleSessionInitializedEvent(eventId, offsetTime, config.SessionId, config.SeasonId, fleetAId, default, fleetBId, playerB, 10, 0, false));
        Assert.Throws<ArgumentException>(() => new BattleSessionInitializedEvent(eventId, offsetTime, config.SessionId, config.SeasonId, fleetAId, playerA, default, playerB, 10, 0, false));
        Assert.Throws<ArgumentException>(() => new BattleSessionInitializedEvent(eventId, offsetTime, config.SessionId, config.SeasonId, fleetAId, playerA, fleetBId, default, 10, 0, false));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BattleSessionInitializedEvent(eventId, offsetTime, config.SessionId, config.SeasonId, fleetAId, playerA, fleetBId, playerB, 0, 0, false));

        BattleSessionCancelledEvent cancelEvt = new(eventId, offsetTime, config.SessionId, "Err", "Msg");
        Assert.Equal(cancelEvt, JsonSerializer.Deserialize<BattleSessionCancelledEvent>(JsonSerializer.Serialize(cancelEvt, options), options));
        Assert.Throws<ArgumentException>(() => new BattleSessionCancelledEvent(Guid.Empty, offsetTime, config.SessionId, "Err", "Msg"));
        Assert.Throws<ArgumentException>(() => new BattleSessionCancelledEvent(eventId, default, config.SessionId, "Err", "Msg"));
        Assert.Throws<ArgumentException>(() => new BattleSessionCancelledEvent(eventId, offsetTime, default, "Err", "Msg"));
        Assert.Throws<ArgumentException>(() => new BattleSessionCancelledEvent(eventId, offsetTime, config.SessionId, " ", "Msg"));
        Assert.Throws<ArgumentException>(() => new BattleSessionCancelledEvent(eventId, offsetTime, config.SessionId, "Err", " "));

        BattleTickIncrementedEvent tickEvt = new(eventId, offsetTime, config.SessionId, 0);
        Assert.Equal(tickEvt, JsonSerializer.Deserialize<BattleTickIncrementedEvent>(JsonSerializer.Serialize(tickEvt, options), options));
        Assert.Throws<ArgumentException>(() => new BattleTickIncrementedEvent(Guid.Empty, offsetTime, config.SessionId, 0));
        Assert.Throws<ArgumentException>(() => new BattleTickIncrementedEvent(eventId, default, config.SessionId, 0));
        Assert.Throws<ArgumentException>(() => new BattleTickIncrementedEvent(eventId, offsetTime, default, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BattleTickIncrementedEvent(eventId, offsetTime, config.SessionId, -1));

        BattleCommandBlockedEvent blockEvt = new(eventId, offsetTime, config.SessionId, 0, fleetAId, shipA, "Move", ruleId, "Err", "Msg");
        Assert.Equal(blockEvt, JsonSerializer.Deserialize<BattleCommandBlockedEvent>(JsonSerializer.Serialize(blockEvt, options), options));
        Assert.Throws<ArgumentException>(() => new BattleCommandBlockedEvent(Guid.Empty, offsetTime, config.SessionId, 0, fleetAId, shipA, "Move", null, "Err", "Msg"));
        Assert.Throws<ArgumentException>(() => new BattleCommandBlockedEvent(eventId, default, config.SessionId, 0, fleetAId, shipA, "Move", null, "Err", "Msg"));
        Assert.Throws<ArgumentException>(() => new BattleCommandBlockedEvent(eventId, offsetTime, default, 0, fleetAId, shipA, "Move", null, "Err", "Msg"));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BattleCommandBlockedEvent(eventId, offsetTime, config.SessionId, -1, fleetAId, shipA, "Move", null, "Err", "Msg"));
        Assert.Throws<ArgumentException>(() => new BattleCommandBlockedEvent(eventId, offsetTime, config.SessionId, 0, default, shipA, "Move", null, "Err", "Msg"));
        Assert.Throws<ArgumentException>(() => new BattleCommandBlockedEvent(eventId, offsetTime, config.SessionId, 0, fleetAId, default, "Move", null, "Err", "Msg"));
        Assert.Throws<ArgumentException>(() => new BattleCommandBlockedEvent(eventId, offsetTime, config.SessionId, 0, fleetAId, shipA, " ", null, "Err", "Msg"));
        Assert.Throws<ArgumentException>(() => new BattleCommandBlockedEvent(eventId, offsetTime, config.SessionId, 0, fleetAId, shipA, "Move", default(RuleId), "Err", "Msg"));
        Assert.Throws<ArgumentException>(() => new BattleCommandBlockedEvent(eventId, offsetTime, config.SessionId, 0, fleetAId, shipA, "Move", null, " ", "Msg"));
        Assert.Throws<ArgumentException>(() => new BattleCommandBlockedEvent(eventId, offsetTime, config.SessionId, 0, fleetAId, shipA, "Move", null, "Err", " "));

        BattleCommandRejectedEvent rejectEvt = new(eventId, offsetTime, config.SessionId, 0, fleetAId, shipA, "Move", "Err", "Msg");
        Assert.Equal(rejectEvt, JsonSerializer.Deserialize<BattleCommandRejectedEvent>(JsonSerializer.Serialize(rejectEvt, options), options));
        Assert.Throws<ArgumentException>(() => new BattleCommandRejectedEvent(Guid.Empty, offsetTime, config.SessionId, 0, fleetAId, shipA, "Move", "Err", "Msg"));
        Assert.Throws<ArgumentException>(() => new BattleCommandRejectedEvent(eventId, default, config.SessionId, 0, fleetAId, shipA, "Move", "Err", "Msg"));
        Assert.Throws<ArgumentException>(() => new BattleCommandRejectedEvent(eventId, offsetTime, default, 0, fleetAId, shipA, "Move", "Err", "Msg"));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BattleCommandRejectedEvent(eventId, offsetTime, config.SessionId, -1, fleetAId, shipA, "Move", "Err", "Msg"));
        Assert.Throws<ArgumentException>(() => new BattleCommandRejectedEvent(eventId, offsetTime, config.SessionId, 0, default, shipA, "Move", "Err", "Msg"));
        Assert.Throws<ArgumentException>(() => new BattleCommandRejectedEvent(eventId, offsetTime, config.SessionId, 0, fleetAId, default, "Move", "Err", "Msg"));
        Assert.Throws<ArgumentException>(() => new BattleCommandRejectedEvent(eventId, offsetTime, config.SessionId, 0, fleetAId, shipA, " ", "Err", "Msg"));
        Assert.Throws<ArgumentException>(() => new BattleCommandRejectedEvent(eventId, offsetTime, config.SessionId, 0, fleetAId, shipA, "Move", " ", "Msg"));
        Assert.Throws<ArgumentException>(() => new BattleCommandRejectedEvent(eventId, offsetTime, config.SessionId, 0, fleetAId, shipA, "Move", "Err", " "));

        BattleOutcomeEvaluation finishedOutcome = BattleOutcomeEvaluation.Draw(VictoryDrawReason.MutualDestruction);
        BattleSessionFinishedEvent finishEvt = new(eventId, offsetTime, config.SessionId, 0, finishedOutcome);
        Assert.Equal(finishEvt, JsonSerializer.Deserialize<BattleSessionFinishedEvent>(JsonSerializer.Serialize(finishEvt, options), options));
        Assert.Throws<ArgumentException>(() => new BattleSessionFinishedEvent(Guid.Empty, offsetTime, config.SessionId, 0, finishedOutcome));
        Assert.Throws<ArgumentException>(() => new BattleSessionFinishedEvent(eventId, default, config.SessionId, 0, finishedOutcome));
        Assert.Throws<ArgumentException>(() => new BattleSessionFinishedEvent(eventId, offsetTime, default, 0, finishedOutcome));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BattleSessionFinishedEvent(eventId, offsetTime, config.SessionId, -1, finishedOutcome));
        Assert.Throws<ArgumentNullException>(() => new BattleSessionFinishedEvent(eventId, offsetTime, config.SessionId, 0, null!));
    }

    [Fact]
    public void StepTick_ShouldIsolateBotAndCommandExceptionsAndRespectPluginMissileInterceptionBeforeShipImpact()
    {
        FixedTimeProvider clock = new(BaseTimestamp);
        ShipClass corvette = CreateShipClass(maxHull: 100, maxShield: 50, speed: 5.0, hitboxRadius: 2.0);
        WeaponCatalog weapons = CreateWeaponCatalog(clock);

        FleetId f1 = FleetId.New();
        FleetId f2 = FleetId.New();
        PlayerId p1 = PlayerId.New();
        PlayerId p2 = PlayerId.New();
        ShipId s1 = ShipId.New();
        ShipId s2 = ShipId.New();

        // 1. Rogue bot throwing in GetCommands + Rogue command throwing in Execute must be caught and recorded cleanly.
        BattleSession faultSession = BattleSession.Create(
            CreateConfig(maxTicks: 5),
            new BattleFleetParticipant(
                BuildSingleShipFleet(f1, p1, s1, corvette, Vector2D.Create(10.0, 50.0).Value, DiscreteAngle.Create(0).Value),
                new DelegateBotCommandSource(_ => throw new InvalidOperationException("Bot crashed!"))),
            new BattleFleetParticipant(
                BuildSingleShipFleet(f2, p2, s2, corvette, Vector2D.Create(90.0, 50.0).Value, DiscreteAngle.Create(4).Value),
                new DelegateBotCommandSource(_ => [new ThrowingBattleCommand(s2)])),
            weapons,
            clock);

        DomainResult<TickExecutionReport> faultTick = faultSession.StepTick();
        Assert.True(faultTick.IsSuccess);
        Assert.Contains(faultTick.Value.TickEvents, e => e is BattleCommandRejectedEvent r && r.ErrorCode == "BattleSession.BotException");
        Assert.Contains(faultTick.Value.TickEvents, e => e is BattleCommandRejectedEvent r && r.ErrorCode == "BattleSession.CommandException");

        // 2. Global chronological CCD: plugin inspects TryGetScheduledMissileImpactTime and intercepts missile before ship hit -> 0 damage!
        bool sawScheduledImpact = false;
        bool sawMissingImpact = false;
        RecordingRulePipeline interceptingPipeline = new(
            onPhase: ctx =>
            {
                if (ctx.Phase == TickPhase.TickStart)
                {
                    sawMissingImpact = !ctx.TryGetScheduledMissileImpactTime(MissileId.New(), out _);
                }
                else if (ctx.Phase == TickPhase.CollisionResolution && ctx.MissileTrajectories.Count > 0)
                {
                    MissileId missileId = ctx.MissileTrajectories[0].MissileId;
                    sawScheduledImpact = ctx.TryGetScheduledMissileImpactTime(missileId, out double toi) && toi >= 0.0 && toi <= 1.0;
                    Assert.True(ctx.DeactivateMissile(missileId, MissileDeactivationReason.HitTarget).IsSuccess);
                }
            });

        BattleSession interceptSession = BattleSession.Create(
            CreateConfig(maxTicks: 5),
            new BattleFleetParticipant(
                BuildSingleShipFleet(f1, p1, s1, corvette, Vector2D.Create(10.0, 50.0).Value, DiscreteAngle.Create(0).Value),
                new DelegateBotCommandSource(_ => [LaunchMissileCommand.Create(s1, LaserWeaponId).Value])),
            new BattleFleetParticipant(
                BuildSingleShipFleet(f2, p2, s2, corvette, Vector2D.Create(30.0, 50.0).Value, DiscreteAngle.Create(4).Value),
                new DelegateBotCommandSource(_ => [])),
            weapons,
            clock,
            new BattleSessionPolicies { RulePipeline = interceptingPipeline });

        DomainResult<TickExecutionReport> interceptTick = interceptSession.StepTick();
        Assert.True(interceptTick.IsSuccess);
        Assert.True(sawMissingImpact);
        Assert.True(sawScheduledImpact);
        Assert.DoesNotContain(interceptTick.Value.TickEvents, static e => e is DirectHitRecordedEvent);
        Assert.Equal(50, interceptTick.Value.RadarSnapshot.Fleets.First(f => f.FleetId == f2).Ships[0].Shield.Current);
    }

    private sealed class ThrowingBattleCommand(ShipId shipId) : IBattleCommand
    {
        public ShipId ShipId { get; } = shipId;

        public string CommandType => "FaultyCommand";

        public DomainResult Execute(IBattleCommandContext context)
        {
            throw new InvalidOperationException("Command exploded!");
        }
    }

    private static BattleSessionConfig CreateConfig(int maxTicks = 20, int seed = 42)
    {
        return BattleSessionConfig.Create(
            SessionId.New(),
            SeasonId.Create("season-2026"),
            StandardArena,
            maxTicks,
            seed).Value;
    }

    private static ShipClass CreateShipClass(
        int maxHull = 100,
        int maxShield = 50,
        double speed = 5.0,
        double hitboxRadius = 2.0)
    {
        ShipClass shipClass = ShipClass.Create(
            ShipClassId.Create("corvette"),
            "Corvette",
            maxHull,
            maxShield,
            speed,
            hitboxRadius,
            baseFuelCapacity: 100,
            baseAmmoCapacity: 10).Value;
        return shipClass.Publish().Value;
    }

    private static WeaponCatalog CreateWeaponCatalog(TimeProvider clock)
    {
        WeaponCatalog catalog = new(clock);

        WeaponType laser = WeaponType.Create(
            LaserWeaponId, "Laser", damage: 50, missileSpeed: 40.0, blastRadius: 1.5, cooldownTicks: 1).Value;
        _ = catalog.RegisterAndPublish(laser);

        WeaponType fastTorpedo = WeaponType.Create(
            FastTorpedoWeaponId, "Fast Torpedo", damage: 60, missileSpeed: 500.0, blastRadius: 1.5, cooldownTicks: 0).Value;
        _ = catalog.RegisterAndPublish(fastTorpedo);

        WeaponType draft = WeaponType.Create(
            DraftWeaponId, "Draft", damage: 10, missileSpeed: 20.0, blastRadius: 1.0, cooldownTicks: 0).Value;
        _ = catalog.Register(draft);

        return catalog;
    }

    private static FleetComposition BuildSingleShipFleet(
        FleetId fleetId,
        PlayerId playerId,
        ShipId shipId,
        ShipClass shipClass,
        Vector2D position,
        DiscreteAngle heading,
        SectorBounds? bounds = null)
    {
        FleetCompositionBuilder builder = new();
        builder
            .ForFleet(fleetId, playerId)
            .WithinBounds(bounds ?? StandardArena)
            .AddShip(shipId, shipClass, position, heading);
        return builder.Build().Value;
    }

    private sealed class DelegateBotCommandSource : IBotCommandSource
    {
        private readonly Func<BotDecisionContext, IReadOnlyList<IBattleCommand>> _selector;

        public DelegateBotCommandSource(Func<BotDecisionContext, IReadOnlyList<IBattleCommand>> selector)
        {
            _selector = selector;
        }

        public IReadOnlyList<IBattleCommand> GetCommands(BotDecisionContext context)
        {
            return _selector(context);
        }
    }

    private sealed class RecordingRulePipeline : IRuleExecutionPipeline
    {
        private readonly Func<BattleActionContext, ActionInterceptionDecision>? _onBefore;
        private readonly Action<BattleActionContext>? _onAfter;
        private readonly Action<ITickPhaseContext>? _onPhase;

        public RecordingRulePipeline(
            Func<BattleActionContext, ActionInterceptionDecision>? onBefore = null,
            Action<BattleActionContext>? onAfter = null,
            Action<ITickPhaseContext>? onPhase = null)
        {
            _onBefore = onBefore;
            _onAfter = onAfter;
            _onPhase = onPhase;
        }

        public ActionInterceptionDecision BeforeAction(BattleActionContext context)
        {
            return _onBefore is null ? ActionInterceptionDecision.Allow() : _onBefore(context);
        }

        public void AfterActionCommitted(BattleActionContext context)
        {
            _onAfter?.Invoke(context);
        }

        public void OnTickPhase(ITickPhaseContext context)
        {
            _onPhase?.Invoke(context);
        }
    }

    private sealed class RecordingPublisher : IIntegrationEventPublisher
    {
        public List<IIntegrationEvent> PublishedEvents { get; } = [];

        public Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken = default)
            where TEvent : class, IIntegrationEvent
        {
            PublishedEvents.Add(integrationEvent);
            return Task.CompletedTask;
        }
    }

    private sealed class RogueEnemyTargetCommand : IBattleCommand
    {
        private readonly ShipId _enemyShipId;

        public RogueEnemyTargetCommand(ShipId declaredShipId, ShipId enemyShipId)
        {
            ShipId = declaredShipId;
            _enemyShipId = enemyShipId;
        }

        public ShipId ShipId { get; }

        public string CommandType => "Test.Rogue";

        public DomainResult Execute(IBattleCommandContext context)
        {
            return context.MoveShip(_enemyShipId);
        }
    }

    private sealed class InvalidRotateCommand : IBattleCommand
    {
        public InvalidRotateCommand(ShipId shipId)
        {
            ShipId = shipId;
        }

        public ShipId ShipId { get; }

        public string CommandType => "Test.InvalidRotate";

        public DomainResult Execute(IBattleCommandContext context)
        {
            return context.RotateShip(ShipId, RotationDirection.Clockwise, steps: 0);
        }
    }

    [Fact]
    public void BattleSession_ShouldEnforceSingleMoveSingleRotatePerTickAndBlockShipCollisions()
    {
        FixedTimeProvider clock = new(BaseTimestamp);
        WeaponCatalog weapons = CreateWeaponCatalog(clock);
        ShipClass hullClass = CreateShipClass(maxHull: 20, maxShield: 0, speed: 5.0, hitboxRadius: 3.0);

        FleetId fleetAId = FleetId.Parse("11111111-0000-0000-0000-000000000001");
        FleetId fleetBId = FleetId.Parse("22222222-0000-0000-0000-000000000002");
        PlayerId playerA = PlayerId.Parse("33333333-0000-0000-0000-000000000001");
        PlayerId playerB = PlayerId.Parse("44444444-0000-0000-0000-000000000002");
        ShipId shipA = ShipId.New();
        ShipId shipB = ShipId.New();

        // Distance between A (20, 50) and B (30, 50) is 10. Hitbox sum is 6.
        // Moving once puts A at (25, 50) -> distance 5 < 6 -> blocked by ShipCollisionBlocked!
        // First test duplicate move & duplicate rotate in a single tick with B far away at (80, 50).
        FleetComposition compA = BuildSingleShipFleet(
            fleetAId, playerA, shipA, hullClass, Vector2D.Create(20.0, 50.0).Value, DiscreteAngle.Create(0, 8).Value);
        FleetComposition compBFar = BuildSingleShipFleet(
            fleetBId, playerB, shipB, hullClass, Vector2D.Create(80.0, 50.0).Value, DiscreteAngle.Create(4, 8).Value);

        BattleSession dupSession = BattleSession.Create(
            CreateConfig(maxTicks: 5),
            new BattleFleetParticipant(compA, new DelegateBotCommandSource(ctx => ctx.TickNumber == 1
                ?
                [
                    MoveShipCommand.Create(shipA).Value,
                    MoveShipCommand.Create(shipA).Value,
                    RotateShipCommand.Create(shipA, RotationDirection.CounterClockwise, 1).Value,
                    RotateShipCommand.Create(shipA, RotationDirection.CounterClockwise, 1).Value,
                ]
                : [])),
            new BattleFleetParticipant(compBFar, new DelegateBotCommandSource(_ => [])),
            weapons,
            clock);

        TickExecutionReport dupTick = dupSession.StepTick().Value;
        BattleCommandRejectedEvent[] rejections = dupTick.TickEvents.OfType<BattleCommandRejectedEvent>().ToArray();
        Assert.Contains(rejections, static r => r.ErrorCode == "BattleSession.AlreadyMovedThisTick");
        Assert.Contains(rejections, static r => r.ErrorCode == "BattleSession.AlreadyRotatedThisTick");
        Assert.Equal(25.0, dupSession.Fleets[0].Ships[0].Position.X, 6);
        Assert.Equal(1, dupSession.Fleets[0].Ships[0].Heading.Direction);

        // Now place shipB at (30, 50) and an already-destroyed wreck via laser on tick 2:
        // Tick 1: A tries to move into (25, 50) -> dist 5 < 6 -> ShipCollisionBlocked!
        // Tick 1 also fires laser -> kills fragile B (20 hull, laser deals 40) at tick 1.
        // Add a second alive ship B2 far away so the battle stays Running on tick 2, and A can fly right over dead B!
        ShipId shipB2 = ShipId.New();
        FleetCompositionBuilder builderBClose = new();
        _ = builderBClose
            .ForFleet(fleetBId, playerB)
            .WithinBounds(StandardArena)
            .AddShip(shipB, hullClass, Vector2D.Create(30.0, 50.0).Value, DiscreteAngle.Create(4, 8).Value)
            .AddShip(shipB2, hullClass, Vector2D.Create(180.0, 180.0).Value, DiscreteAngle.Create(4, 8).Value);
        FleetComposition compBClose = builderBClose.Build().Value;

        BattleSession collSession = BattleSession.Create(
            CreateConfig(maxTicks: 5),
            new BattleFleetParticipant(compA, new DelegateBotCommandSource(ctx => ctx.TickNumber switch
            {
                1 =>
                [
                    MoveShipCommand.Create(shipA).Value,
                    LaunchMissileCommand.Create(shipA, LaserWeaponId).Value,
                ],
                2 => [MoveShipCommand.Create(shipA).Value],
                _ => [],
            })),
            new BattleFleetParticipant(compBClose, new DelegateBotCommandSource(_ => [])),
            weapons,
            clock);

        TickExecutionReport tick1 = collSession.StepTick().Value;
        Assert.Contains(tick1.TickEvents.OfType<BattleCommandRejectedEvent>(), static r => r.ErrorCode == "BattleSession.ShipCollisionBlocked");
        Assert.Equal(20.0, collSession.Fleets[0].Ships[0].Position.X, 6);
        Assert.True(collSession.Fleets[1].TryGetShip(shipB, out SpaceShip? destroyedB));
        Assert.False(destroyedB.IsAlive);

        TickExecutionReport tick2 = collSession.StepTick().Value;
        Assert.DoesNotContain(tick2.TickEvents.OfType<BattleCommandRejectedEvent>(), static r => r.ErrorCode == "BattleSession.ShipCollisionBlocked");
        Assert.Equal(25.0, collSession.Fleets[0].Ships[0].Position.X, 6);
    }

    [Fact]
    public void StepTick_PostCommitHookException_ShouldPreserveEntityEventsAndReportHookError()
    {
        FixedTimeProvider clock = new(BaseTimestamp);
        WeaponCatalog weapons = CreateWeaponCatalog(clock);
        FleetId fleetAId = FleetId.Parse("00000000-0000-0000-0000-0000000000a1");
        FleetId fleetBId = FleetId.Parse("00000000-0000-0000-0000-0000000000b1");
        ShipId shipA = ShipId.New();
        ShipId shipB = ShipId.New();
        ShipClass cls = CreateShipClass(maxHull: 100, maxShield: 50, speed: 5.0, hitboxRadius: 2.0);
        FleetComposition compA = BuildSingleShipFleet(
            fleetAId, PlayerId.New(), shipA, cls, Vector2D.Create(20.0, 50.0).Value, DiscreteAngle.Create(0, 8).Value);
        FleetComposition compB = BuildSingleShipFleet(
            fleetBId, PlayerId.New(), shipB, cls, Vector2D.Create(150.0, 50.0).Value, DiscreteAngle.Create(4, 8).Value);

        BattleSession session = BattleSession.Create(
            CreateConfig(maxTicks: 5),
            new BattleFleetParticipant(compA, new DelegateBotCommandSource(_ => [MoveShipCommand.Create(shipA).Value])),
            new BattleFleetParticipant(compB, new DelegateBotCommandSource(_ => [])),
            weapons,
            clock,
            new BattleSessionPolicies { RulePipeline = new ThrowingAfterCommitPipeline() });

        TickExecutionReport report = session.StepTick().Value;
        Assert.Equal(25.0, session.Fleets[0].Ships[0].Position.X, 6);
        Assert.Single(report.TickEvents.OfType<ShipMovedEvent>());
        Assert.Empty(session.Fleets[0].Ships[0].DomainEvents);
        Assert.Contains(
            report.TickEvents.OfType<BattlePostCommitHookFailedEvent>(),
            static r => r.ErrorCode == "BattleSession.PostCommitHookException");
        Assert.DoesNotContain(report.TickEvents.OfType<BattleCommandRejectedEvent>(), static _ => true);

        // Constructor guards and JSON round-trip for BattlePostCommitHookFailedEvent.
        BattlePostCommitHookFailedEvent hookEvent = report.TickEvents.OfType<BattlePostCommitHookFailedEvent>().Single();
        string hookJson = JsonSerializer.Serialize(hookEvent);
        BattlePostCommitHookFailedEvent restoredHook = JsonSerializer.Deserialize<BattlePostCommitHookFailedEvent>(hookJson)!;
        Assert.Equal(hookEvent, restoredHook);
        Assert.Throws<ArgumentException>(() => new BattlePostCommitHookFailedEvent(Guid.Empty, BaseTimestamp, SessionId.New(), 1, fleetAId, shipA, "Battle.Move", "E", "m"));
        Assert.Throws<ArgumentException>(() => new BattlePostCommitHookFailedEvent(Guid.NewGuid(), default, SessionId.New(), 1, fleetAId, shipA, "Battle.Move", "E", "m"));
        Assert.Throws<ArgumentException>(() => new BattlePostCommitHookFailedEvent(Guid.NewGuid(), BaseTimestamp, default, 1, fleetAId, shipA, "Battle.Move", "E", "m"));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BattlePostCommitHookFailedEvent(Guid.NewGuid(), BaseTimestamp, SessionId.New(), -1, fleetAId, shipA, "Battle.Move", "E", "m"));
        Assert.Throws<ArgumentException>(() => new BattlePostCommitHookFailedEvent(Guid.NewGuid(), BaseTimestamp, SessionId.New(), 1, default, shipA, "Battle.Move", "E", "m"));
        Assert.Throws<ArgumentException>(() => new BattlePostCommitHookFailedEvent(Guid.NewGuid(), BaseTimestamp, SessionId.New(), 1, fleetAId, default, "Battle.Move", "E", "m"));
        Assert.Throws<ArgumentException>(() => new BattlePostCommitHookFailedEvent(Guid.NewGuid(), BaseTimestamp, SessionId.New(), 1, fleetAId, shipA, " ", "E", "m"));
        Assert.Throws<ArgumentException>(() => new BattlePostCommitHookFailedEvent(Guid.NewGuid(), BaseTimestamp, SessionId.New(), 1, fleetAId, shipA, "Battle.Move", " ", "m"));
        Assert.Throws<ArgumentException>(() => new BattlePostCommitHookFailedEvent(Guid.NewGuid(), BaseTimestamp, SessionId.New(), 1, fleetAId, shipA, "Battle.Move", "E", " "));
    }

    [Fact]
    public void StepTick_PolicyFailuresAndForeignWinner_ShouldReturnFailureWithoutCorruptingStatus()
    {
        FixedTimeProvider clock = new(BaseTimestamp);
        WeaponCatalog weapons = CreateWeaponCatalog(clock);
        FleetId fleetAId = FleetId.Parse("00000000-0000-0000-0000-0000000000a2");
        FleetId fleetBId = FleetId.Parse("00000000-0000-0000-0000-0000000000b2");
        PlayerId playerA = PlayerId.New();
        PlayerId playerB = PlayerId.New();
        ShipId shipA = ShipId.New();
        ShipId shipB = ShipId.New();
        ShipClass cls = CreateShipClass(maxHull: 100, maxShield: 50, speed: 5.0, hitboxRadius: 2.0);
        FleetComposition compA = BuildSingleShipFleet(
            fleetAId, playerA, shipA, cls, Vector2D.Create(20.0, 50.0).Value, DiscreteAngle.Create(0, 8).Value);
        FleetComposition compB = BuildSingleShipFleet(
            fleetBId, playerB, shipB, cls, Vector2D.Create(30.0, 50.0).Value, DiscreteAngle.Create(4, 8).Value);

        // 1. Initial sensor policy failure throws on BattleSession.Create.
        Assert.Throws<InvalidOperationException>(() => BattleSession.Create(
            CreateConfig(maxTicks: 5),
            new BattleFleetParticipant(compA, new DelegateBotCommandSource(_ => [])),
            new BattleFleetParticipant(compB, new DelegateBotCommandSource(_ => [])),
            weapons,
            clock,
            new BattleSessionPolicies { SensorPolicy = new FailingSensorPolicy(failAtTick: 0) }));

        // 2. Runtime sensor policy failure happens BEFORE TickStart hooks and rolls back CurrentTick.
        int tickStartCalls = 0;
        BattleSession sensorFailSession = BattleSession.Create(
            CreateConfig(maxTicks: 5),
            new BattleFleetParticipant(compA, new DelegateBotCommandSource(_ => [])),
            new BattleFleetParticipant(compB, new DelegateBotCommandSource(_ => [])),
            weapons,
            clock,
            new BattleSessionPolicies
            {
                SensorPolicy = new FailingSensorPolicy(failAtTick: 1),
                RulePipeline = new CountingTickPhasePipeline(() => tickStartCalls++),
            });
        DomainResult<TickExecutionReport> sensorFail = sensorFailSession.StepTick();
        Assert.True(sensorFail.IsFailure);
        Assert.Equal("Sensor.Boom", sensorFail.Error.Code);
        Assert.Equal(0, sensorFailSession.CurrentTick);
        Assert.Equal(0, tickStartCalls);

        // 3. Damage model failure returns Failure cleanly without throwing.
        BattleSession damageFailSession = BattleSession.Create(
            CreateConfig(maxTicks: 5),
            new BattleFleetParticipant(compA, new DelegateBotCommandSource(ctx => ctx.TickNumber == 1 ? [LaunchMissileCommand.Create(shipA, LaserWeaponId).Value] : [])),
            new BattleFleetParticipant(compB, new DelegateBotCommandSource(_ => [])),
            weapons,
            clock,
            new BattleSessionPolicies { DamageModel = new FailingDamageModel() });
        DomainResult<TickExecutionReport> damageFail = damageFailSession.StepTick();
        Assert.True(damageFail.IsFailure);
        Assert.Equal("Damage.Boom", damageFail.Error.Code);

        // 4. Victory policy failure and foreign WinnerPlayerId keep Status Running and CompletedEvent null.
        BattleSession victoryFailSession = BattleSession.Create(
            CreateConfig(maxTicks: 5),
            new BattleFleetParticipant(compA, new DelegateBotCommandSource(_ => [])),
            new BattleFleetParticipant(compB, new DelegateBotCommandSource(_ => [])),
            weapons,
            clock,
            new BattleSessionPolicies { VictoryPolicy = new StubVictoryPolicy(DomainResult.Failure<BattleOutcomeEvaluation>("Victory.Boom", "boom")) });
        DomainResult<TickExecutionReport> victoryFail = victoryFailSession.StepTick();
        Assert.True(victoryFail.IsFailure);
        Assert.Equal("Victory.Boom", victoryFail.Error.Code);
        Assert.Equal(BattleSessionStatus.Running, victoryFailSession.Status);

        BattleSession foreignWinnerSession = BattleSession.Create(
            CreateConfig(maxTicks: 5),
            new BattleFleetParticipant(compA, new DelegateBotCommandSource(_ => [])),
            new BattleFleetParticipant(compB, new DelegateBotCommandSource(_ => [])),
            weapons,
            clock,
            new BattleSessionPolicies
            {
                VictoryPolicy = new StubVictoryPolicy(
                    DomainResult.Success(BattleOutcomeEvaluation.Victory(fleetAId, PlayerId.New()))),
            });
        DomainResult<TickExecutionReport> foreignWinner = foreignWinnerSession.StepTick();
        Assert.True(foreignWinner.IsFailure);
        Assert.Equal("BattleSession.InvalidWinnerPlayer", foreignWinner.Error.Code);
        Assert.Equal(BattleSessionStatus.Running, foreignWinnerSession.Status);
        Assert.Null(foreignWinnerSession.CompletedEvent);

        // Mismatched WinnerFleetId/WinnerPlayerId pair (fleetA with playerB) also rejected cleanly.
        BattleSession mismatchedPairSession = BattleSession.Create(
            CreateConfig(maxTicks: 5),
            new BattleFleetParticipant(compA, new DelegateBotCommandSource(_ => [])),
            new BattleFleetParticipant(compB, new DelegateBotCommandSource(_ => [])),
            weapons,
            clock,
            new BattleSessionPolicies
            {
                VictoryPolicy = new StubVictoryPolicy(
                    DomainResult.Success(BattleOutcomeEvaluation.Victory(fleetAId, playerB))),
            });
        DomainResult<TickExecutionReport> mismatchedPair = mismatchedPairSession.StepTick();
        Assert.True(mismatchedPair.IsFailure);
        Assert.Equal("BattleSession.InvalidWinnerPlayer", mismatchedPair.Error.Code);
        Assert.Equal(BattleSessionStatus.Running, mismatchedPairSession.Status);
        Assert.Null(mismatchedPairSession.CompletedEvent);
    }

    [Fact]
    public void StepTick_MultipleMissileHits_ShouldCommitEventsInChronologicalTimeOfImpactOrder()
    {
        FixedTimeProvider clock = new(BaseTimestamp);
        WeaponCatalog weapons = CreateWeaponCatalog(clock);
        FleetId fleetAId = FleetId.Parse("00000000-0000-0000-0000-0000000000c1");
        FleetId fleetBId = FleetId.Parse("00000000-0000-0000-0000-0000000000c2");
        ShipId shipA = ShipId.New();
        ShipId shipB = ShipId.New();
        ShipClass cls = CreateShipClass(maxHull: 100, maxShield: 50, speed: 1.0, hitboxRadius: 2.0);
        FleetComposition compA = BuildSingleShipFleet(
            fleetAId, PlayerId.New(), shipA, cls, Vector2D.Create(20.0, 50.0).Value, DiscreteAngle.Create(0, 8).Value);
        FleetComposition compB = BuildSingleShipFleet(
            fleetBId, PlayerId.New(), shipB, cls, Vector2D.Create(29.0, 50.0).Value, DiscreteAngle.Create(4, 8).Value);

        // Fire slow laser first (smaller deterministic MissileId, hits later) and fast torpedo second (larger MissileId, hits earlier).
        BattleSession session = BattleSession.Create(
            CreateConfig(maxTicks: 5),
            new BattleFleetParticipant(compA, new DelegateBotCommandSource(ctx => ctx.TickNumber == 1
                ? [LaunchMissileCommand.Create(shipA, LaserWeaponId).Value, LaunchMissileCommand.Create(shipA, FastTorpedoWeaponId).Value]
                : [])),
            new BattleFleetParticipant(compB, new DelegateBotCommandSource(_ => [])),
            weapons,
            clock);

        TickExecutionReport report = session.StepTick().Value;
        DirectHitRecordedEvent[] hits = report.TickEvents.OfType<DirectHitRecordedEvent>().ToArray();
        Assert.Equal(2, hits.Length);
        Assert.True(hits[0].TimeOfImpact <= hits[1].TimeOfImpact);
        Assert.True(hits[0].TimeOfImpact < hits[1].TimeOfImpact);
    }

    private sealed class CountingTickPhasePipeline(Action onTickPhase) : IRuleExecutionPipeline
    {
        public ActionInterceptionDecision BeforeAction(BattleActionContext context) => ActionInterceptionDecision.Allow();

        public void AfterActionCommitted(BattleActionContext context)
        {
        }

        public void OnTickPhase(ITickPhaseContext context) => onTickPhase();
    }

    private sealed class ThrowingAfterCommitPipeline : IRuleExecutionPipeline
    {
        public ActionInterceptionDecision BeforeAction(BattleActionContext context) => ActionInterceptionDecision.Allow();

        public void AfterActionCommitted(BattleActionContext context) => throw new InvalidOperationException("post-commit boom");

        public void OnTickPhase(ITickPhaseContext context)
        {
        }
    }

    private sealed class FailingSensorPolicy(int failAtTick) : ISensorVisibilityPolicy
    {
        public SensorProfile Profile => SensorProfile.Create(visionRadius: 100.0, refreshIntervalTicks: 1).Value;

        public IReadOnlyList<IDomainEvent> DomainEvents => [];

        public DomainResult Configure(SensorProfile profile) => DomainResult.Success();

        public bool ShouldRecalculate(int tickNumber) => true;

        public DomainResult<FleetVisibilitySnapshot> ComputeVisibility(
            FleetAggregate observerFleet,
            IReadOnlyList<FleetAggregate> allFleets,
            IReadOnlyList<MissileEntity> activeMissiles,
            int tickNumber)
        {
            return tickNumber == failAtTick
                ? DomainResult.Failure<FleetVisibilitySnapshot>("Sensor.Boom", "sensor failed")
                : DomainResult.Success(new FleetVisibilitySnapshot(observerFleet.Id, tickNumber, [], []));
        }

        public void ClearDomainEvents()
        {
        }
    }

    private sealed class FailingDamageModel : IDamageModel
    {
        public DamageModelConfig Configuration => DamageModelConfig.Standard;

        public IReadOnlyList<IDomainEvent> DomainEvents => [];

        public DomainResult Configure(DamageModelConfig configuration) => DomainResult.Success();

        public DomainResult<DamageBreakdown> CalculateDamage(int rawDamage, HitPoints currentShield)
            => DomainResult.Failure<DamageBreakdown>("Damage.Boom", "damage failed");

        public void ClearDomainEvents()
        {
        }
    }

    private sealed class StubVictoryPolicy(DomainResult<BattleOutcomeEvaluation> result) : IVictoryConditionsPolicy
    {
        public DomainResult<BattleOutcomeEvaluation> Evaluate(
            IReadOnlyList<FleetAggregate> fleets,
            int currentTick,
            int maxTicks) => result;
    }

    private sealed record TestHookEvent(
        Guid EventId,
        DateTimeOffset OccurredAtUtc,
        int TickNumber,
        TickPhase Phase) : IDomainEvent;
}
