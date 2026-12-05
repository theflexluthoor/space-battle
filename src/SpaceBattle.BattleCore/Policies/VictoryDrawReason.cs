namespace SpaceBattle.BattleCore.Policies;

/// <summary>
/// Reason why a battle evaluated to a draw outcome (Flow 3.11).
/// </summary>
public enum VictoryDrawReason
{
    MutualDestruction = 1,
    TickLimitReached = 2,
}
