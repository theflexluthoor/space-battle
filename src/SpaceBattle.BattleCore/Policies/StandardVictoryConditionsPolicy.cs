using SpaceBattle.BattleCore.Entities;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Policies;

/// <summary>
/// Standard victory conditions policy (Flow 3.11):
/// - If all fleets are destroyed simultaneously -> Draw (MutualDestruction), never Victory;
/// - If exactly one fleet retains operational ships -> Victory for that fleet;
/// - If currentTick >= maxTicks with multiple fleets alive -> Draw (TickLimitReached);
/// - Otherwise -> InProgress.
/// </summary>
public sealed class StandardVictoryConditionsPolicy : IVictoryConditionsPolicy
{
    public DomainResult<BattleOutcomeEvaluation> Evaluate(
        IReadOnlyList<FleetAggregate> fleets,
        int currentTick,
        int maxTicks)
    {
        ArgumentNullException.ThrowIfNull(fleets);

        if (currentTick < 0)
        {
            return DomainResult.Failure<BattleOutcomeEvaluation>(
                "VictoryConditions.NegativeTick",
                "Current tick cannot be negative.");
        }

        if (maxTicks <= 0)
        {
            return DomainResult.Failure<BattleOutcomeEvaluation>(
                "VictoryConditions.InvalidMaxTicks",
                "Maximum ticks must be strictly positive.");
        }

        if (fleets.Count < 2)
        {
            return DomainResult.Failure<BattleOutcomeEvaluation>(
                "VictoryConditions.InsufficientFleets",
                "At least two fleets are required to evaluate battle outcome.");
        }

        HashSet<FleetId> seenFleets = [];
        FleetAggregate? soleSurvivor = null;
        int aliveFleetCount = 0;

        foreach (FleetAggregate fleet in fleets)
        {
            if (fleet is null)
            {
                return DomainResult.Failure<BattleOutcomeEvaluation>(
                    "VictoryConditions.NullFleet",
                    "Fleet list cannot contain null elements.");
            }

            if (!seenFleets.Add(fleet.Id))
            {
                return DomainResult.Failure<BattleOutcomeEvaluation>(
                    "VictoryConditions.DuplicateFleet",
                    $"Fleet '{fleet.Id}' appears more than once.");
            }

            if (!fleet.IsDestroyed)
            {
                aliveFleetCount++;
                soleSurvivor = fleet;
            }
        }

        if (aliveFleetCount == 0)
        {
            return DomainResult.Success(BattleOutcomeEvaluation.Draw(VictoryDrawReason.MutualDestruction));
        }

        if (aliveFleetCount == 1)
        {
            return DomainResult.Success(BattleOutcomeEvaluation.Victory(soleSurvivor!.Id, soleSurvivor.PlayerId));
        }

        if (currentTick >= maxTicks)
        {
            return DomainResult.Success(BattleOutcomeEvaluation.Draw(VictoryDrawReason.TickLimitReached));
        }

        return DomainResult.Success(BattleOutcomeEvaluation.InProgress());
    }
}
