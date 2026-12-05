namespace SpaceBattle.BattleCore.Policies;

/// <summary>
/// Evaluated battle progression status produced by <see cref="IVictoryConditionsPolicy"/> (Flow 3.11).
/// </summary>
public enum VictoryEvaluationStatus
{
    InProgress = 1,
    Victory = 2,
    Draw = 3,
}
