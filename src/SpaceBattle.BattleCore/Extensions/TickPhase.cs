namespace SpaceBattle.BattleCore.Extensions;

/// <summary>
/// Deterministic phases within a single battle tick where external environment plugins execute (Flows 3.1, 4.4-4.7).
/// </summary>
public enum TickPhase
{
    TickStart = 0,
    EnvironmentMovement = 1,
    CollisionResolution = 2,
    TickEnd = 3,
}
