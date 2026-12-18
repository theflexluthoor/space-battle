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
using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Tests;

public sealed class ExtensionPortsTests
{
    private static readonly DateTimeOffset BaseTimestamp = new(2026, 12, 9, 10, 0, 0, TimeSpan.FromHours(3));

    [Fact]
    public void ActionInterceptionDecision_AllowAndBlock_ShouldEnforceInvariants()
    {
        ActionInterceptionDecision allowed = ActionInterceptionDecision.Allow();
        Assert.True(allowed.IsAllowed);
        Assert.False(allowed.IsBlocked);
        Assert.Null(allowed.BlockedByRuleId);
        Assert.Null(allowed.Reason);
        Assert.Equal(ActionInterceptionDecision.Allowed, allowed);

        DomainError error = new("Fuel.Insufficient", "Not enough fuel.");
        RuleId ruleId = RuleId.Create("fuel-rule");

        ActionInterceptionDecision blockedWithoutRule = ActionInterceptionDecision.Block(error);
        Assert.False(blockedWithoutRule.IsAllowed);
        Assert.True(blockedWithoutRule.IsBlocked);
        Assert.Null(blockedWithoutRule.BlockedByRuleId);
        Assert.Equal(error, blockedWithoutRule.Reason);

        ActionInterceptionDecision blockedWithRule = ActionInterceptionDecision.Block(error, ruleId);
        Assert.True(blockedWithRule.IsBlocked);
        Assert.Equal(ruleId, blockedWithRule.BlockedByRuleId);
        Assert.Equal(error, blockedWithRule.Reason);

        Assert.Throws<ArgumentNullException>(() => ActionInterceptionDecision.Block(null!));
        Assert.Throws<ArgumentException>(() => ActionInterceptionDecision.Block(error, default(RuleId)));
    }

    [Fact]
    public void BattleActionContext_ShouldValidateArgumentsNormalizeUtcAndRecordEvents()
    {
        SessionId sessionId = SessionId.New();
        FleetId fleetId = FleetId.New();
        ShipId shipId = ShipId.New();
        WeaponTypeId weaponId = WeaponTypeId.Create("torpedo");
        ShipTelemetry telemetry = CreateSampleTelemetry(shipId, fleetId);
        List<IDomainEvent> recorded = [];

        Assert.Throws<ArgumentException>(() => new BattleActionContext(
            default, 1, fleetId, shipId, MoveShipCommand.CanonicalType, telemetry, BaseTimestamp, recorded.Add));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BattleActionContext(
            sessionId, -1, fleetId, shipId, MoveShipCommand.CanonicalType, telemetry, BaseTimestamp, recorded.Add));
        Assert.Throws<ArgumentException>(() => new BattleActionContext(
            sessionId, 1, default, shipId, MoveShipCommand.CanonicalType, telemetry, BaseTimestamp, recorded.Add));
        Assert.Throws<ArgumentException>(() => new BattleActionContext(
            sessionId, 1, fleetId, default, MoveShipCommand.CanonicalType, telemetry, BaseTimestamp, recorded.Add));
        Assert.Throws<ArgumentException>(() => new BattleActionContext(
            sessionId, 1, fleetId, shipId, "   ", telemetry, BaseTimestamp, recorded.Add));
        Assert.Throws<ArgumentNullException>(() => new BattleActionContext(
            sessionId, 1, fleetId, shipId, MoveShipCommand.CanonicalType, null!, BaseTimestamp, recorded.Add));
        Assert.Throws<ArgumentNullException>(() => new BattleActionContext(
            sessionId, 1, fleetId, shipId, MoveShipCommand.CanonicalType, telemetry, BaseTimestamp, null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BattleActionContext(
            sessionId, 1, fleetId, shipId, RotateShipCommand.CanonicalType, telemetry, BaseTimestamp, recorded.Add,
            RotationDirection.Clockwise, -1));
        Assert.Throws<ArgumentException>(() => new BattleActionContext(
            sessionId, 1, fleetId, shipId, MoveShipCommand.CanonicalType, telemetry, default, recorded.Add));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BattleActionContext(
            sessionId, 1, fleetId, shipId, RotateShipCommand.CanonicalType, telemetry, BaseTimestamp, recorded.Add,
            (RotationDirection)99, 1));
        Assert.Throws<ArgumentException>(() => new BattleActionContext(
            sessionId, 1, fleetId, shipId, LaunchMissileCommand.CanonicalType, telemetry, BaseTimestamp, recorded.Add,
            weaponTypeId: default(WeaponTypeId)));

        BattleActionContext context = new(
            sessionId,
            tickNumber: 4,
            fleetId,
            shipId,
            LaunchMissileCommand.CanonicalType,
            telemetry,
            BaseTimestamp,
            recorded.Add,
            RotationDirection.CounterClockwise,
            rotationSteps: 2,
            weaponTypeId: weaponId);

        Assert.Equal(sessionId, context.SessionId);
        Assert.Equal(4, context.TickNumber);
        Assert.Equal(fleetId, context.FleetId);
        Assert.Equal(shipId, context.ShipId);
        Assert.Equal(LaunchMissileCommand.CanonicalType, context.ActionType);
        Assert.Same(telemetry, context.Ship);
        Assert.Equal(TimeSpan.Zero, context.OccurredAtUtc.Offset);
        Assert.Equal(BaseTimestamp.ToUniversalTime(), context.OccurredAtUtc);
        Assert.Equal(RotationDirection.CounterClockwise, context.RotationDirection);
        Assert.Equal(2, context.RotationSteps);
        Assert.Equal(weaponId, context.WeaponTypeId);

        SamplePluginDomainEvent pluginEvent = new(Guid.NewGuid(), BaseTimestamp.ToUniversalTime(), "ok");
        context.RecordDomainEvent(pluginEvent);
        Assert.Single(recorded);
        Assert.Same(pluginEvent, recorded[0]);

        Assert.Throws<ArgumentNullException>(() => context.RecordDomainEvent(null!));
    }

    [Fact]
    public void TrajectoriesAndNoOpRuleExecutionPipeline_ShouldBehaveAsNullObject()
    {
        ShipId shipId = ShipId.New();
        FleetId fleetId = FleetId.New();
        MissileId missileId = MissileId.New();
        SweptCircle sweep = SweptCircle.Create(Vector2D.Zero, Vector2D.Create(5.0, 0.0).Value, 1.5).Value;

        ShipTickTrajectory shipTrajectory = new(shipId, fleetId, sweep);
        MissileTickTrajectory missileTrajectory = new(missileId, fleetId, sweep);

        Assert.Equal(shipId, shipTrajectory.ShipId);
        Assert.Equal(fleetId, shipTrajectory.FleetId);
        Assert.Equal(sweep, shipTrajectory.Sweep);

        Assert.Equal(missileId, missileTrajectory.MissileId);
        Assert.Equal(fleetId, missileTrajectory.OwnerFleetId);
        Assert.Equal(sweep, missileTrajectory.Sweep);

        NoOpRuleExecutionPipeline pipeline = new();
        List<IDomainEvent> events = [];
        BattleActionContext actionContext = new(
            SessionId.New(),
            1,
            fleetId,
            shipId,
            MoveShipCommand.CanonicalType,
            CreateSampleTelemetry(shipId, fleetId),
            BaseTimestamp,
            events.Add);

        ActionInterceptionDecision decision = pipeline.BeforeAction(actionContext);
        Assert.True(decision.IsAllowed);
        pipeline.AfterActionCommitted(actionContext);
        pipeline.OnTickPhase(new StubTickPhaseContext());
        Assert.Empty(events);

        Assert.Throws<ArgumentNullException>(() => pipeline.BeforeAction(null!));
        Assert.Throws<ArgumentNullException>(() => pipeline.AfterActionCommitted(null!));
        Assert.Throws<ArgumentNullException>(() => pipeline.OnTickPhase(null!));
    }

    [Fact]
    public void ActionInterceptionDecision_JsonRoundTrip_ShouldValidateInvariants()
    {
        JsonSerializerOptions options = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault };

        ActionInterceptionDecision allowed = ActionInterceptionDecision.Allow();
        Assert.Equal(allowed, JsonSerializer.Deserialize<ActionInterceptionDecision>(
            JsonSerializer.Serialize(allowed, options), options));

        ActionInterceptionDecision blocked = ActionInterceptionDecision.Block(
            new DomainError("Rule.Blocked", "Blocked."), RuleId.Create("rule-1"));
        Assert.Equal(blocked, JsonSerializer.Deserialize<ActionInterceptionDecision>(
            JsonSerializer.Serialize(blocked, options), options));

        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ActionInterceptionDecision>(
            "{\"IsBlocked\":false,\"BlockedByRuleId\":\"rule-1\"}", options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ActionInterceptionDecision>(
            "{\"IsBlocked\":false,\"Reason\":{\"Code\":\"E\",\"Message\":\"M\"}}", options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ActionInterceptionDecision>(
            "{\"IsBlocked\":true}", options));
    }

    private static ShipTelemetry CreateSampleTelemetry(ShipId shipId, FleetId fleetId)
    {
        return new ShipTelemetry(
            shipId,
            fleetId,
            ShipClassId.Create("corvette"),
            Vector2D.Zero,
            DiscreteAngle.Create(0, 8).Value,
            5.0,
            HitPoints.Full(50).Value,
            HitPoints.Full(100).Value,
            ShipStatus.Alive);
    }

    private sealed record SamplePluginDomainEvent(
        Guid EventId,
        DateTimeOffset OccurredAtUtc,
        string Note) : IDomainEvent;

    private sealed class StubTickPhaseContext : ITickPhaseContext
    {
        public SessionId SessionId { get; } = SessionId.New();

        public int TickNumber => 1;

        public TickPhase Phase => TickPhase.TickStart;

        public SectorBounds SectorBounds { get; } = SectorBounds.CreateFromSize(100.0, 100.0).Value;

        public DateTimeOffset OccurredAtUtc => BaseTimestamp.ToUniversalTime();

        public IRandomSource RandomSource { get; } = new SeededRandomSource(1);

        public ICollisionDetector CollisionDetector { get; } = new ContinuousCollisionDetector();

        public IReadOnlyList<FleetAggregate> Fleets => Array.Empty<FleetAggregate>();

        public IReadOnlyList<ShipTickTrajectory> ShipTrajectories => Array.Empty<ShipTickTrajectory>();

        public IReadOnlyList<MissileTickTrajectory> MissileTrajectories => Array.Empty<MissileTickTrajectory>();

        public bool TryGetScheduledMissileImpactTime(MissileId missileId, out double timeOfImpact)
        {
            timeOfImpact = default;
            return false;
        }

        public DomainResult QueueShipDamage(ShipId shipId, int rawDamage) => DomainResult.Success();

        public DomainResult DeactivateMissile(MissileId missileId, MissileDeactivationReason reason) => DomainResult.Success();

        public void RecordDomainEvent(IDomainEvent domainEvent)
        {
        }
    }
}
