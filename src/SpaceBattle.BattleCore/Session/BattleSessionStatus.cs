namespace SpaceBattle.BattleCore.Session;

/// <summary>
/// Lifecycle status of a <see cref="BattleSession"/> aggregate (Flows 3.1, 3.6, 3.10).
/// </summary>
public enum BattleSessionStatus
{
    Running = 0,
    Completed = 1,
    Cancelled = 2,
}
