namespace SpaceBattle.Tournament.RatingSystem;

/// <summary>
/// Strategy interface for calculating raw tournament rating deltas from a completed match (Flow 5.1).
/// </summary>
public interface IRatingCalculator
{
    RatingCalculationResult Calculate(RatingCalculationRequest request);
}
