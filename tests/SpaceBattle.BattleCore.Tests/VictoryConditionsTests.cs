using SpaceBattle.BattleCore.Catalogs;
using SpaceBattle.BattleCore.Entities;
using SpaceBattle.BattleCore.Policies;
using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Tests;

public sealed class VictoryConditionsTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 5, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void BattleOutcomeEvaluation_FactoriesAndEvent_ShouldEnforceInvariants()
    {
        BattleOutcomeEvaluation inProgress = BattleOutcomeEvaluation.InProgress();
        Assert.Equal(VictoryEvaluationStatus.InProgress, inProgress.Status);
        Assert.False(inProgress.IsFinished);
        Assert.Null(inProgress.WinnerFleetId);
        Assert.Null(inProgress.WinnerPlayerId);
        Assert.Null(inProgress.DrawReason);

        FleetId fleetId = FleetId.New();
        PlayerId playerId = PlayerId.New();
        BattleOutcomeEvaluation victory = BattleOutcomeEvaluation.Victory(fleetId, playerId);
        Assert.Equal(VictoryEvaluationStatus.Victory, victory.Status);
        Assert.True(victory.IsFinished);
        Assert.Equal(fleetId, victory.WinnerFleetId);
        Assert.Equal(playerId, victory.WinnerPlayerId);
        Assert.Null(victory.DrawReason);

        BattleOutcomeEvaluation draw = BattleOutcomeEvaluation.Draw(VictoryDrawReason.MutualDestruction);
        Assert.Equal(VictoryEvaluationStatus.Draw, draw.Status);
        Assert.True(draw.IsFinished);
        Assert.Equal(VictoryDrawReason.MutualDestruction, draw.DrawReason);

        Assert.Throws<ArgumentException>(() => BattleOutcomeEvaluation.Victory(default, playerId));
        Assert.Throws<ArgumentException>(() => BattleOutcomeEvaluation.Victory(fleetId, default));
        Assert.Throws<ArgumentOutOfRangeException>(() => BattleOutcomeEvaluation.Draw((VictoryDrawReason)999));

        Guid eventId = Guid.NewGuid();
        BattleOutcomeEvaluatedEvent evt = new(eventId, BaseTime, 12, draw);
        Assert.Equal(eventId, evt.EventId);
        Assert.Equal(BaseTime, evt.OccurredAtUtc);
        Assert.Equal(12, evt.TickNumber);
        Assert.Equal(draw, evt.Evaluation);
    }

    [Fact]
    public void StandardVictoryConditionsPolicy_Evaluate_ShouldHandleInProgressVictoryMutualDestructionAndTickLimit()
    {
        StandardVictoryConditionsPolicy policy = new();
        FixedTimeProvider clock = new(BaseTime);
        (FleetAggregate fleetA, ShipId shipA) = CreateSingleShipFleet(clock, Vector2D.Zero);
        (FleetAggregate fleetB, ShipId shipB) = CreateSingleShipFleet(clock, Vector2D.Create(20.0, 0.0).Value);

        // Both alive before maxTicks -> InProgress
        BattleOutcomeEvaluation ongoing = policy.Evaluate([fleetA, fleetB], currentTick: 5, maxTicks: 100).Value;
        Assert.Equal(VictoryEvaluationStatus.InProgress, ongoing.Status);

        // Both alive at maxTicks -> Draw (TickLimitReached)
        BattleOutcomeEvaluation timeLimit = policy.Evaluate([fleetA, fleetB], currentTick: 100, maxTicks: 100).Value;
        Assert.Equal(VictoryEvaluationStatus.Draw, timeLimit.Status);
        Assert.Equal(VictoryDrawReason.TickLimitReached, timeLimit.DrawReason);

        // Destroy Fleet B -> Victory for Fleet A
        Assert.True(fleetB.ApplyDamageToShip(shipB, rawDamage: 500).IsSuccess);
        BattleOutcomeEvaluation victory = policy.Evaluate([fleetA, fleetB], currentTick: 10, maxTicks: 100).Value;
        Assert.Equal(VictoryEvaluationStatus.Victory, victory.Status);
        Assert.Equal(fleetA.Id, victory.WinnerFleetId);
        Assert.Equal(fleetA.PlayerId, victory.WinnerPlayerId);

        // Destroy Fleet A as well -> Simultaneous destruction => Draw (MutualDestruction), never Victory (Flow 3.11)
        Assert.True(fleetA.ApplyDamageToShip(shipA, rawDamage: 500).IsSuccess);
        BattleOutcomeEvaluation mutualDraw = policy.Evaluate([fleetA, fleetB], currentTick: 10, maxTicks: 100).Value;
        Assert.Equal(VictoryEvaluationStatus.Draw, mutualDraw.Status);
        Assert.Equal(VictoryDrawReason.MutualDestruction, mutualDraw.DrawReason);
    }

    [Fact]
    public void StandardVictoryConditionsPolicy_EvaluateWithInvalidInputs_ShouldFail()
    {
        StandardVictoryConditionsPolicy policy = new();
        FixedTimeProvider clock = new(BaseTime);
        (FleetAggregate fleetA, _) = CreateSingleShipFleet(clock, Vector2D.Zero);
        (FleetAggregate fleetB, _) = CreateSingleShipFleet(clock, Vector2D.Create(20.0, 0.0).Value);

        Assert.Throws<ArgumentNullException>(() => policy.Evaluate(null!, 0, 10));
        Assert.True(policy.Evaluate([fleetA, fleetB], currentTick: -1, maxTicks: 10).IsFailure);
        Assert.True(policy.Evaluate([fleetA, fleetB], currentTick: 0, maxTicks: 0).IsFailure);
        Assert.True(policy.Evaluate([fleetA], currentTick: 0, maxTicks: 10).IsFailure);
        Assert.True(policy.Evaluate([fleetA, null!], currentTick: 0, maxTicks: 10).IsFailure);
        Assert.True(policy.Evaluate([fleetA, fleetA], currentTick: 0, maxTicks: 10).IsFailure);
    }

    private static (FleetAggregate Fleet, ShipId ShipId) CreateSingleShipFleet(TimeProvider clock, Vector2D position)
    {
        ShipClass shipClass = ShipClass.Create(
            ShipClassId.Create("corvette"),
            "Corvette",
            maxHull: 50,
            maxShield: 20,
            speed: 4.0,
            hitboxRadius: 1.5,
            baseFuelCapacity: 10,
            baseAmmoCapacity: 4).Value;
        Assert.True(shipClass.Publish().IsSuccess);

        FleetId fleetId = FleetId.New();
        ShipId shipId = ShipId.New();
        SpaceShip ship = SpaceShip.Create(
            shipId,
            fleetId,
            shipClass,
            position,
            DiscreteAngle.Create(0, 8).Value,
            clock).Value;

        FleetAggregate fleet = FleetAggregate.Create(fleetId, PlayerId.New(), [ship], clock).Value;
        return (fleet, shipId);
    }
}
