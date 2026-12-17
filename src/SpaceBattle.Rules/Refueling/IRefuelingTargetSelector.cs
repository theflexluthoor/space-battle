namespace SpaceBattle.Rules.Refueling;

/// <summary>
/// Strategy port selecting the highest-priority allied ship requiring refueling (Flow 4.6, HS-8; Strategy + DIP).
/// </summary>
public interface IRefuelingTargetSelector
{
    RefuelingTargetCandidate? SelectTarget(
        RefuelerUnit refueler,
        IReadOnlyList<RefuelingTargetCandidate> candidates);
}
