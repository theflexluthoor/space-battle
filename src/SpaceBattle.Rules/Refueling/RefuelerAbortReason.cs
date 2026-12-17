namespace SpaceBattle.Rules.Refueling;

/// <summary>
/// Reason why a refueler aborted its current approach, docking, or transfer attempt (Flow 4.6, HS-8).
/// </summary>
public enum RefuelerAbortReason
{
    ApproachTimeout = 1,
    TargetDestroyed = 2,
    TargetNoLongerNeedsFuel = 3,
    OutOfRange = 4,
    RefuelerEmpty = 5,
}
