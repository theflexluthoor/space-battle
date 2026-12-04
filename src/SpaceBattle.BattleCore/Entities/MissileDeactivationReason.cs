namespace SpaceBattle.BattleCore.Entities;

/// <summary>
/// Reason why an active missile transitioned to the inactive state.
/// </summary>
public enum MissileDeactivationReason
{
    HitTarget = 1,
    OutOfBounds = 2,
}
