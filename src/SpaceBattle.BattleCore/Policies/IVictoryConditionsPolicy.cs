using SpaceBattle.BattleCore.Entities;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Policies;

/// <summary>
/// Domain policy strategy evaluating whether a battle continues, ends in victory, or ends in a draw (Flow 3.11).
/// </summary>
public interface IVictoryConditionsPolicy
{
    DomainResult<BattleOutcomeEvaluation> Evaluate(
        IReadOnlyList<FleetAggregate> fleets,
        int currentTick,
        int maxTicks);
}
