namespace SpaceBattle.Rules.Refueling;

/// <summary>
/// Deterministic target selection strategy choosing the allied ship with the lowest relative fuel level
/// at or below <see cref="RefuelerConfig.LowFuelThresholdRatio"/>, breaking ties by shortest distance
/// and then canonically by <c>ShipId ASC</c> (Flow 4.6, HS-8).
/// </summary>
public sealed class LowestFuelTargetSelector : IRefuelingTargetSelector
{
    public RefuelingTargetCandidate? SelectTarget(
        RefuelerUnit refueler,
        IReadOnlyList<RefuelingTargetCandidate> candidates)
    {
        ArgumentNullException.ThrowIfNull(refueler);
        ArgumentNullException.ThrowIfNull(candidates);

        double threshold = refueler.Configuration.LowFuelThresholdRatio;
        RefuelingTargetCandidate? best = null;

        for (int i = 0; i < candidates.Count; i++)
        {
            RefuelingTargetCandidate? candidate = candidates[i];
            if (candidate is null || candidate.FuelRatio > threshold)
            {
                continue;
            }

            if (best is null || IsBetterCandidate(candidate, best))
            {
                best = candidate;
            }
        }

        return best;
    }

    private static bool IsBetterCandidate(
        RefuelingTargetCandidate candidate,
        RefuelingTargetCandidate currentBest)
    {
        int ratioComparison = candidate.FuelRatio.CompareTo(currentBest.FuelRatio);
        if (ratioComparison != 0)
        {
            return ratioComparison < 0;
        }

        int distanceComparison = candidate.Distance.CompareTo(currentBest.Distance);
        if (distanceComparison != 0)
        {
            return distanceComparison < 0;
        }

        return candidate.ShipId.CompareTo(currentBest.ShipId) < 0;
    }
}
