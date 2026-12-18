using System.Collections.ObjectModel;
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

namespace SpaceBattle.Rules.Tests;

public sealed class RuleBusTests
{
    private static readonly DateTimeOffset BaseTimestamp = new(2026, 12, 10, 15, 0, 0, TimeSpan.FromHours(3));

    [Fact]
    public void RulePlugin_Create_ShouldValidateIdAndBehavior()
    {
        RuleId id = RuleId.Create("rules.fuel");
        RecordingActionInterceptor actionInterceptor = new("fuel");
        RecordingTickHook tickHook = new("env");

        Assert.Equal("RulePlugin.EmptyId", RulePlugin.Create(default, 10, actionInterceptor).Error!.Code);
        Assert.Equal("RulePlugin.NoBehavior", RulePlugin.Create(id, 10).Error!.Code);

        RulePlugin actionOnly = RulePlugin.Create(id, 10, actionInterceptor: actionInterceptor).Value;
        Assert.Equal(id, actionOnly.Id);
        Assert.Equal(10, actionOnly.Priority);
        Assert.Same(actionInterceptor, actionOnly.ActionInterceptor);
        Assert.Null(actionOnly.TickPhaseHook);

        RulePlugin tickOnly = RulePlugin.Create(RuleId.Create("rules.meteo"), 20, tickPhaseHook: tickHook).Value;
        Assert.Null(tickOnly.ActionInterceptor);
        Assert.Same(tickHook, tickOnly.TickPhaseHook);

        RulePlugin combined = RulePlugin.Create(RuleId.Create("rules.both"), 5, actionInterceptor, tickHook).Value;
        Assert.Same(actionInterceptor, combined.ActionInterceptor);
        Assert.Same(tickHook, combined.TickPhaseHook);
    }

    [Fact]
    public void RuleBusBuilder_ShouldValidatePluginsAndOmitBuildFromInterface()
    {
        // Verify Builder interface omits Build/GetResult (PRAC05 / LEC07 LSP rule)
        Assert.Null(typeof(IRuleBusBuilder).GetMethod("Build"));
        Assert.Throws<ArgumentNullException>(() => new RuleBusBuilder(null!));

        FixedTimeProvider clock = new(BaseTimestamp);
        RecordingActionInterceptor interceptor = new("sample");

        RuleBusBuilder nullPluginBuilder = new(clock);
        Assert.IsAssignableFrom<IRuleBusBuilder>(nullPluginBuilder);
        _ = nullPluginBuilder.AddPlugin(null!);
        Assert.Equal("RuleBus.NullPlugin", nullPluginBuilder.Build().Error!.Code);

        RuleBusBuilder emptyIdBuilder = new(clock);
        _ = emptyIdBuilder.AddPlugin(new CustomRulePlugin(default, 1, interceptor, null));
        Assert.Equal("RuleBus.EmptyRuleId", emptyIdBuilder.Build().Error!.Code);

        RuleBusBuilder emptyBehaviorBuilder = new(clock);
        _ = emptyBehaviorBuilder.AddPlugin(new CustomRulePlugin(RuleId.Create("rules.empty"), 1, null, null));
        Assert.Equal("RuleBus.EmptyPluginBehavior", emptyBehaviorBuilder.Build().Error!.Code);

        RulePlugin p1 = RulePlugin.Create(RuleId.Create("rules.dup"), 1, interceptor).Value;
        RulePlugin p2 = RulePlugin.Create(RuleId.Create("rules.dup"), 2, interceptor).Value;
        RuleBusBuilder duplicateBuilder = new(clock);
        _ = duplicateBuilder.AddPlugin(p1).AddPlugin(p2);
        Assert.Equal("RuleBus.DuplicateRuleId", duplicateBuilder.Build().Error!.Code);

        // Empty RuleBus works cleanly with no attached plugins and emits no TickPhase events
        RuleBus emptyBus = new RuleBusBuilder(clock).Build().Value;
        Assert.Empty(emptyBus.Plugins);
        Assert.Empty(emptyBus.DomainEvents);

        BattleActionContext actionCtx = CreateActionContext();
        Assert.True(emptyBus.BeforeAction(actionCtx).IsAllowed);
        emptyBus.AfterActionCommitted(actionCtx);

        FakeTickPhaseContext tickCtx = new(SessionId.New(), 1, TickPhase.TickStart, BaseTimestamp);
        emptyBus.OnTickPhase(tickCtx);
        Assert.Empty(tickCtx.RecordedEvents);
        Assert.Empty(emptyBus.DomainEvents);
    }

    [Fact]
    public void RuleBus_ShouldExecuteDeterministicallyByPriorityThenRuleId_RegardlessOfRegistrationOrder_HS9()
    {
        FixedTimeProvider clock = new(BaseTimestamp);
        List<string> trace = [];

        RulePlugin highPriorityZ = RulePlugin.Create(
            RuleId.Create("rules.z-low"),
            priority: 100,
            new RecordingActionInterceptor("z-low", trace),
            new RecordingTickHook("z-low", trace)).Value;

        RulePlugin tieB = RulePlugin.Create(
            RuleId.Create("rules.b-mid"),
            priority: 10,
            new RecordingActionInterceptor("b-mid", trace),
            new RecordingTickHook("b-mid", trace)).Value;

        RulePlugin tieA = RulePlugin.Create(
            RuleId.Create("rules.a-mid"),
            priority: 10,
            new RecordingActionInterceptor("a-mid", trace),
            new RecordingTickHook("a-mid", trace)).Value;

        RulePlugin firstPlugin = RulePlugin.Create(
            RuleId.Create("rules.first"),
            priority: 1,
            new RecordingActionInterceptor("first", trace),
            new RecordingTickHook("first", trace)).Value;

        // Register in scrambled order
        RuleBusBuilder builder = new(clock);
        _ = builder
            .AddPlugin(highPriorityZ)
            .AddPlugin(tieB)
            .AddPlugin(tieA)
            .AddPlugin(firstPlugin);

        RuleBus bus = builder.Build().Value;

        Assert.Equal(
            [firstPlugin.Id, tieA.Id, tieB.Id, highPriorityZ.Id],
            bus.Plugins.Select(static p => p.Id).ToArray());

        Assert.Equal(4, bus.DomainEvents.Count);
        Assert.All(bus.DomainEvents, static e => Assert.IsType<RulePluginAttachedEvent>(e));

        BattleActionContext actionContext = CreateActionContext();
        Assert.True(bus.BeforeAction(actionContext).IsAllowed);
        bus.AfterActionCommitted(actionContext);

        FakeTickPhaseContext tickContext = new(SessionId.New(), 3, TickPhase.EnvironmentMovement, BaseTimestamp);
        bus.OnTickPhase(tickContext);

        Assert.Equal(
            [
                "before:first", "before:a-mid", "before:b-mid", "before:z-low",
                "commit:first", "commit:a-mid", "commit:b-mid", "commit:z-low",
                "tick:first:EnvironmentMovement", "tick:a-mid:EnvironmentMovement",
                "tick:b-mid:EnvironmentMovement", "tick:z-low:EnvironmentMovement",
            ],
            trace);

        RuleInterceptorsAppliedEvent appliedEvent = Assert.IsType<RuleInterceptorsAppliedEvent>(
            Assert.Single(tickContext.RecordedEvents));
        Assert.Equal(4, appliedEvent.ExecutedPluginCount);
        Assert.Equal(3, appliedEvent.TickNumber);
        Assert.Equal(TickPhase.EnvironmentMovement, appliedEvent.Phase);

        RuleBusExecutionLog log = bus.CaptureExecutionLog();
        Assert.Equal(4, log.AttachedPlugins.Count);
        Assert.Equal(firstPlugin.Id, log.AttachedPlugins[0].Id);
        Assert.Equal(1, log.AttachedPlugins[0].Priority);
        Assert.True(log.AttachedPlugins[0].HasActionInterceptor);
        Assert.True(log.AttachedPlugins[0].HasTickPhaseHook);

        Assert.Equal(12, bus.ExecutionLogCount);
        Assert.Equal(12, log.Entries.Count);
        Assert.Equal(1, log.Entries[0].SequenceNumber);
        Assert.Equal(1, log.Entries[0].TickNumber);
        Assert.Equal(1, log.Entries[0].Priority);
        Assert.Equal(MoveShipCommand.CanonicalType, log.Entries[0].Detail);
        Assert.Equal(TimeSpan.Zero, log.Entries[0].OccurredAtUtc.Offset);
        Assert.Equal(TimeSpan.Zero, log.Entries[8].OccurredAtUtc.Offset);
        Assert.IsType<ReadOnlyCollection<IRulePlugin>>(bus.Plugins);
        Assert.IsType<ReadOnlyCollection<IDomainEvent>>(bus.DomainEvents);
        Assert.IsType<ReadOnlyCollection<RulePluginDescriptor>>(log.AttachedPlugins);
        Assert.IsType<ReadOnlyCollection<RuleExecutionLogEntry>>(log.Entries);
        Assert.Equal(12, log.Entries[^1].SequenceNumber);
        Assert.Equal(RuleExecutionStage.BeforeAction, log.Entries[0].Stage);
        Assert.Equal(RuleExecutionOutcome.Allowed, log.Entries[0].Outcome);
        Assert.Equal(RuleExecutionStage.AfterActionCommitted, log.Entries[4].Stage);
        Assert.Equal(RuleExecutionOutcome.Committed, log.Entries[4].Outcome);
        Assert.Equal(RuleExecutionStage.TickPhase, log.Entries[8].Stage);
        Assert.Equal(RuleExecutionOutcome.Executed, log.Entries[8].Outcome);

        bus.ClearExecutionLog();
        Assert.Equal(0, bus.ExecutionLogCount);
        RuleBusExecutionLog clearedLog = bus.CaptureExecutionLog();
        Assert.Equal(4, clearedLog.AttachedPlugins.Count);
        Assert.Empty(clearedLog.Entries);

        bus.ClearDomainEvents();
        Assert.Empty(bus.DomainEvents);
    }

    [Fact]
    public void RuleBus_WhenFirstInterceptorBlocks_ShouldShortCircuitAndPreventDownstreamSideEffects()
    {
        FixedTimeProvider clock = new(BaseTimestamp);
        List<string> trace = [];

        RuleId fuelRuleId = RuleId.Create("rules.fuel");
        RuleId ammoRuleId = RuleId.Create("rules.ammo");
        RuleId customBlockerId = RuleId.Create("rules.override");

        // Blocker 1 returns Block WITHOUT explicit BlockedByRuleId -> RuleBus fills plugin.Id automatically
        RecordingActionInterceptor fuelBlocker = new(
            "fuel",
            trace,
            blockDecision: ActionInterceptionDecision.Block(new DomainError("Fuel.Insufficient", "No fuel.")));
        RecordingActionInterceptor downstream = new("ammo", trace);

        RuleBusBuilder builder = new(clock);
        _ = builder
            .AddPlugin(RulePlugin.Create(ammoRuleId, 20, downstream).Value)
            .AddPlugin(RulePlugin.Create(fuelRuleId, 10, fuelBlocker).Value);

        RuleBus bus = builder.Build().Value;

        Assert.Throws<ArgumentNullException>(() => bus.BeforeAction(null!));
        Assert.Throws<ArgumentNullException>(() => bus.AfterActionCommitted(null!));
        Assert.Throws<ArgumentNullException>(() => bus.OnTickPhase(null!));

        ActionInterceptionDecision decision = bus.BeforeAction(CreateActionContext());
        Assert.True(decision.IsBlocked);
        Assert.Equal(fuelRuleId, decision.BlockedByRuleId);
        Assert.Equal("Fuel.Insufficient", decision.Reason!.Code);
        Assert.Equal(["before:fuel"], trace);

        RuleBusExecutionLog log = bus.CaptureExecutionLog();
        RuleExecutionLogEntry blockedEntry = Assert.Single(log.Entries);
        Assert.Equal(RuleExecutionOutcome.Blocked, blockedEntry.Outcome);
        Assert.Equal("Fuel.Insufficient", blockedEntry.ErrorCode);
        Assert.Equal(fuelRuleId, blockedEntry.RuleId);

        // Blocker 2 returns Block WITH explicit BlockedByRuleId -> RuleBus preserves explicit ID
        RecordingActionInterceptor explicitBlocker = new(
            "explicit",
            blockDecision: ActionInterceptionDecision.Block(
                new DomainError("Rule.Blocked", "Explicit rule block."),
                customBlockerId));

        RuleBusBuilder explicitBuilder = new(clock);
        _ = explicitBuilder.AddPlugin(RulePlugin.Create(fuelRuleId, 1, explicitBlocker).Value);
        RuleBus explicitBus = explicitBuilder.Build().Value;

        ActionInterceptionDecision explicitDecision = explicitBus.BeforeAction(CreateActionContext());
        Assert.True(explicitDecision.IsBlocked);
        Assert.Equal(customBlockerId, explicitDecision.BlockedByRuleId);
    }

    [Fact]
    public void RuleBus_Events_ShouldValidateArgumentsAndNormalizeUtc()
    {
        Guid eventId = Guid.NewGuid();
        RuleId ruleId = RuleId.Create("rules.fuel");
        SessionId sessionId = SessionId.New();

        RulePluginAttachedEvent attached = new(eventId, BaseTimestamp, ruleId, 5, true, false);
        Assert.Equal(eventId, attached.EventId);
        Assert.Equal(TimeSpan.Zero, attached.OccurredAtUtc.Offset);
        Assert.Equal(ruleId, attached.RuleId);
        Assert.Equal(5, attached.Priority);
        Assert.True(attached.HasActionInterceptor);
        Assert.False(attached.HasTickPhaseHook);

        RuleInterceptorsAppliedEvent applied = new(eventId, BaseTimestamp, sessionId, 4, TickPhase.TickEnd, 2);
        Assert.Equal(eventId, applied.EventId);
        Assert.Equal(TimeSpan.Zero, applied.OccurredAtUtc.Offset);
        Assert.Equal(sessionId, applied.SessionId);
        Assert.Equal(4, applied.TickNumber);
        Assert.Equal(TickPhase.TickEnd, applied.Phase);
        Assert.Equal(2, applied.ExecutedPluginCount);

        Assert.Throws<ArgumentException>(() => new RulePluginAttachedEvent(Guid.Empty, BaseTimestamp, ruleId, 1, true, false));
        Assert.Throws<ArgumentException>(() => new RulePluginAttachedEvent(eventId, default, ruleId, 1, true, false));
        Assert.Throws<ArgumentException>(() => new RulePluginAttachedEvent(eventId, BaseTimestamp, default, 1, true, false));

        Assert.Throws<ArgumentException>(() => new RuleInterceptorsAppliedEvent(Guid.Empty, BaseTimestamp, sessionId, 1, TickPhase.TickStart, 1));
        Assert.Throws<ArgumentException>(() => new RuleInterceptorsAppliedEvent(eventId, default, sessionId, 1, TickPhase.TickStart, 1));
        Assert.Throws<ArgumentException>(() => new RuleInterceptorsAppliedEvent(eventId, BaseTimestamp, default, 1, TickPhase.TickStart, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RuleInterceptorsAppliedEvent(eventId, BaseTimestamp, sessionId, -1, TickPhase.TickStart, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RuleInterceptorsAppliedEvent(eventId, BaseTimestamp, sessionId, 1, (TickPhase)99, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RuleInterceptorsAppliedEvent(eventId, BaseTimestamp, sessionId, 1, TickPhase.TickStart, -1));

        JsonSerializerOptions options = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault };
        RulePluginAttachedEvent zeroAttached = new(eventId, BaseTimestamp, ruleId, 0, false, false);
        Assert.Equal(zeroAttached, JsonSerializer.Deserialize<RulePluginAttachedEvent>(
            JsonSerializer.Serialize(zeroAttached, options), options));

        RuleInterceptorsAppliedEvent zeroApplied = new(eventId, BaseTimestamp, sessionId, 0, TickPhase.TickStart, 0);
        Assert.Equal(zeroApplied, JsonSerializer.Deserialize<RuleInterceptorsAppliedEvent>(
            JsonSerializer.Serialize(zeroApplied, options), options));

        Assert.Throws<ArgumentException>(() => new RulePluginDescriptor(default, 0, false, false));
        RulePluginDescriptor descriptor = new(ruleId, 0, false, true);
        Assert.Equal(descriptor, JsonSerializer.Deserialize<RulePluginDescriptor>(
            JsonSerializer.Serialize(descriptor, options), options));

        Assert.Throws<ArgumentOutOfRangeException>(() => new RuleExecutionLogEntry(0, 0, ruleId, 0, RuleExecutionStage.BeforeAction, RuleExecutionOutcome.Allowed, "Move", BaseTimestamp));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RuleExecutionLogEntry(1, -1, ruleId, 0, RuleExecutionStage.BeforeAction, RuleExecutionOutcome.Allowed, "Move", BaseTimestamp));
        Assert.Throws<ArgumentException>(() => new RuleExecutionLogEntry(1, 0, default, 0, RuleExecutionStage.BeforeAction, RuleExecutionOutcome.Allowed, "Move", BaseTimestamp));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RuleExecutionLogEntry(1, 0, ruleId, 0, (RuleExecutionStage)99, RuleExecutionOutcome.Allowed, "Move", BaseTimestamp));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RuleExecutionLogEntry(1, 0, ruleId, 0, RuleExecutionStage.BeforeAction, (RuleExecutionOutcome)99, "Move", BaseTimestamp));
        Assert.Throws<ArgumentException>(() => new RuleExecutionLogEntry(1, 0, ruleId, 0, RuleExecutionStage.BeforeAction, RuleExecutionOutcome.Allowed, " ", BaseTimestamp));
        Assert.Throws<ArgumentException>(() => new RuleExecutionLogEntry(1, 0, ruleId, 0, RuleExecutionStage.BeforeAction, RuleExecutionOutcome.Allowed, "Move", default));
        Assert.Throws<ArgumentException>(() => new RuleExecutionLogEntry(1, 0, ruleId, 0, RuleExecutionStage.BeforeAction, RuleExecutionOutcome.Blocked, "Move", BaseTimestamp, "   "));

        RuleExecutionLogEntry entry = new(1, 0, ruleId, 0, RuleExecutionStage.BeforeAction, RuleExecutionOutcome.Blocked, "Move", BaseTimestamp, "Err");
        Assert.Equal(TimeSpan.Zero, entry.OccurredAtUtc.Offset);
        Assert.Equal(entry, JsonSerializer.Deserialize<RuleExecutionLogEntry>(
            JsonSerializer.Serialize(entry, options), options));

        Assert.Throws<ArgumentNullException>(() => new RuleBusExecutionLog(null!, []));
        Assert.Throws<ArgumentException>(() => new RuleBusExecutionLog([null!], []));
        Assert.Throws<ArgumentNullException>(() => new RuleBusExecutionLog([], null!));
        Assert.Throws<ArgumentException>(() => new RuleBusExecutionLog([], [null!]));

        RuleBusExecutionLog executionLog = new([descriptor], [entry]);
        RuleBusExecutionLog restoredLog = JsonSerializer.Deserialize<RuleBusExecutionLog>(
            JsonSerializer.Serialize(executionLog, options), options)!;
        Assert.Equal(executionLog.AttachedPlugins, restoredLog.AttachedPlugins);
        Assert.Equal(executionLog.Entries, restoredLog.Entries);
    }

    [Fact]
    public void MacroRuleBusBuilder_ShouldForwardPluginsToAllInnerBuildersWithoutBuildMethod()
    {
        FixedTimeProvider clock = new(BaseTimestamp);
        Assert.Throws<ArgumentNullException>(() => new MacroRuleBusBuilder(null!));
        Assert.Throws<ArgumentException>(() => new MacroRuleBusBuilder([]));
        Assert.Throws<ArgumentException>(() => new MacroRuleBusBuilder([new RuleBusBuilder(clock), null!]));

        RuleBusBuilder first = new(clock);
        RuleBusBuilder second = new(clock);
        MacroRuleBusBuilder macro = new([first, second]);
        Assert.Equal(2, macro.BuilderCount);

        RulePlugin plugin = RulePlugin.Create(
            RuleId.Create("rules.macro-probe"),
            priority: 10,
            actionInterceptor: new TickConditionalBlocker(blockOnTick: 99)).Value;

        Assert.Same(macro, macro.AddPlugin(plugin));

        RuleBus bus1 = first.Build().Value;
        RuleBus bus2 = second.Build().Value;
        Assert.Single(bus1.Plugins);
        Assert.Single(bus2.Plugins);
        Assert.Equal(plugin.Id, bus1.Plugins[0].Id);
        Assert.Equal(plugin.Id, bus2.Plugins[0].Id);
    }

    [Fact]
    public void RuleBus_IntegratedIntoBattleSession_ShouldBlockBeforeStateMutationAndRecordEvents_OCP()
    {
        FixedTimeProvider clock = new(BaseTimestamp);
        SectorBounds bounds = SectorBounds.CreateFromSize(100.0, 100.0).Value;

        ShipClass corvette = ShipClass.Create(
            ShipClassId.Create("corvette"),
            "Corvette",
            maxHull: 50,
            maxShield: 10,
            speed: 10.0,
            hitboxRadius: 2.0,
            baseFuelCapacity: 10,
            baseAmmoCapacity: 5).Value.Publish().Value;

        WeaponCatalog weaponCatalog = new(clock);
        FleetId f1 = FleetId.Parse("11111111-0000-0000-0000-000000000001");
        FleetId f2 = FleetId.Parse("11111111-0000-0000-0000-000000000002");
        PlayerId p1 = PlayerId.Parse("22222222-0000-0000-0000-000000000001");
        PlayerId p2 = PlayerId.Parse("22222222-0000-0000-0000-000000000002");
        ShipId s1 = ShipId.Parse("33333333-0000-0000-0000-000000000001");
        ShipId s2 = ShipId.Parse("33333333-0000-0000-0000-000000000002");

        FleetCompositionBuilder b1 = new();
        _ = b1.ForFleet(f1, p1).WithinBounds(bounds).AddShip(s1, corvette, Vector2D.Create(20, 50).Value, DiscreteAngle.Create(0).Value);
        FleetCompositionBuilder b2 = new();
        _ = b2.ForFleet(f2, p2).WithinBounds(bounds).AddShip(s2, corvette, Vector2D.Create(80, 50).Value, DiscreteAngle.Create(4).Value);

        // Allow movement on tick 1, block movement on tick 2 (simulating depleted fuel without editing BattleCore!)
        RuleId guardRuleId = RuleId.Create("rules.tick2-block");
        TickConditionalBlocker blocker = new(blockOnTick: 2);
        RecordingTickHook envHook = new("env");

        RuleBusBuilder busBuilder = new(clock);
        _ = busBuilder
            .AddPlugin(RulePlugin.Create(guardRuleId, 10, blocker).Value)
            .AddPlugin(RulePlugin.Create(RuleId.Create("rules.env"), 20, tickPhaseHook: envHook).Value);
        RuleBus ruleBus = busBuilder.Build().Value;

        BattleSessionConfig config = BattleSessionConfig.Create(
            SessionId.New(),
            SeasonId.Create("2026-S1"),
            bounds,
            maxTicks: 10,
            seed: 42).Value;

        BattleSession session = BattleSession.Create(
            config,
            new BattleFleetParticipant(b1.Build().Value, new AlwaysMoveBot(s1)),
            new BattleFleetParticipant(b2.Build().Value, new IdleBot()),
            weaponCatalog,
            clock,
            new BattleSessionPolicies { RulePipeline = ruleBus });

        // Tick 1: allowed -> ship moves from x=20 to x=30
        TickExecutionReport tick1 = session.StepTick().Value;
        Assert.Equal(Vector2D.Create(30, 50).Value, tick1.RadarSnapshot.Fleets[0].Ships[0].Position);
        Assert.Equal(1, blocker.CommitCount);
        Assert.Contains(tick1.TickEvents, static e => e is RuleInterceptorsAppliedEvent);

        // Tick 2: blocked before state mutation -> ship stays at x=30 and CommitCount stays 1
        TickExecutionReport tick2 = session.StepTick().Value;
        Assert.Equal(Vector2D.Create(30, 50).Value, tick2.RadarSnapshot.Fleets[0].Ships[0].Position);
        Assert.Equal(1, blocker.CommitCount);
        BattleCommandBlockedEvent blockedEvt = Assert.Single(tick2.TickEvents.OfType<BattleCommandBlockedEvent>());
        Assert.Equal(guardRuleId, blockedEvt.BlockedByRuleId);
        Assert.Equal("Fuel.Empty", blockedEvt.ErrorCode);
    }

    private static BattleActionContext CreateActionContext()
    {
        ShipTelemetry ship = new(
            ShipId.New(),
            FleetId.New(),
            ShipClassId.Create("corvette"),
            Vector2D.Zero,
            DiscreteAngle.Create(0).Value,
            5.0,
            HitPoints.Full(10).Value,
            HitPoints.Full(50).Value,
            ShipStatus.Alive);

        return new BattleActionContext(
            SessionId.New(),
            tickNumber: 1,
            ship.FleetId,
            ship.Id,
            MoveShipCommand.CanonicalType,
            ship,
            BaseTimestamp,
            static _ => { });
    }

    private sealed class CustomRulePlugin(
        RuleId id,
        int priority,
        IBattleActionInterceptor? actionInterceptor,
        ITickPhaseHook? tickPhaseHook) : IRulePlugin
    {
        public RuleId Id { get; } = id;

        public int Priority { get; } = priority;

        public IBattleActionInterceptor? ActionInterceptor { get; } = actionInterceptor;

        public ITickPhaseHook? TickPhaseHook { get; } = tickPhaseHook;
    }

    private sealed class RecordingActionInterceptor(
        string label,
        List<string>? trace = null,
        ActionInterceptionDecision? blockDecision = null) : IBattleActionInterceptor
    {
        public ActionInterceptionDecision BeforeAction(BattleActionContext context)
        {
            trace?.Add($"before:{label}");
            return blockDecision ?? ActionInterceptionDecision.Allow();
        }

        public void AfterActionCommitted(BattleActionContext context)
        {
            trace?.Add($"commit:{label}");
        }
    }

    private sealed class RecordingTickHook(string label, List<string>? trace = null) : ITickPhaseHook
    {
        public void OnTickPhase(ITickPhaseContext context)
        {
            trace?.Add($"tick:{label}:{context.Phase}");
        }
    }

    private sealed class TickConditionalBlocker(int blockOnTick) : IBattleActionInterceptor
    {
        public int CommitCount { get; private set; }

        public ActionInterceptionDecision BeforeAction(BattleActionContext context)
        {
            return context.TickNumber == blockOnTick
                ? ActionInterceptionDecision.Block(new DomainError("Fuel.Empty", "Fuel depleted."))
                : ActionInterceptionDecision.Allow();
        }

        public void AfterActionCommitted(BattleActionContext context)
        {
            CommitCount++;
        }
    }

    private sealed class AlwaysMoveBot(ShipId shipId) : IBotCommandSource
    {
        public IReadOnlyList<IBattleCommand> GetCommands(BotDecisionContext context)
        {
            return [MoveShipCommand.Create(shipId).Value];
        }
    }

    private sealed class IdleBot : IBotCommandSource
    {
        public IReadOnlyList<IBattleCommand> GetCommands(BotDecisionContext context)
        {
            return [];
        }
    }

    private sealed class FakeTickPhaseContext(
        SessionId sessionId,
        int tickNumber,
        TickPhase phase,
        DateTimeOffset occurredAtUtc) : ITickPhaseContext
    {
        public List<IDomainEvent> RecordedEvents { get; } = [];

        public SessionId SessionId { get; } = sessionId;

        public int TickNumber { get; } = tickNumber;

        public TickPhase Phase { get; } = phase;

        public SectorBounds SectorBounds { get; } = SectorBounds.CreateFromSize(100.0, 100.0).Value;

        public DateTimeOffset OccurredAtUtc { get; } = occurredAtUtc;

        public IRandomSource RandomSource { get; } = new SeededRandomSource(1);

        public ICollisionDetector CollisionDetector { get; } = new ContinuousCollisionDetector();

        public IReadOnlyList<FleetAggregate> Fleets { get; } = [];

        public IReadOnlyList<ShipTickTrajectory> ShipTrajectories { get; } = [];

        public IReadOnlyList<MissileTickTrajectory> MissileTrajectories { get; } = [];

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
            RecordedEvents.Add(domainEvent);
        }
    }
}
