using System.Collections.Frozen;

using SpaceBattle.Contracts.Events;

namespace SpaceBattle.Tournament.RatingSystem;

/// <summary>
/// Standard Elo rating calculation strategy supporting victory, defeat, and draw outcomes.
/// </summary>
public sealed class EloRatingCalculator : IRatingCalculator
{
    private static readonly FrozenDictionary<BattleOutcome, Func<RatingCalculationRequest, (double First, double Second)>> OutcomeScorers =
        new Dictionary<BattleOutcome, Func<RatingCalculationRequest, (double First, double Second)>>
        {
            [BattleOutcome.Victory] = ScoreVictory,
            [BattleOutcome.Draw] = ScoreDraw,
        }.ToFrozenDictionary();

    public EloRatingCalculator(EloRatingConfig? config = null)
    {
        EloRatingConfig resolved = config ?? EloRatingConfig.Default;
        if (!resolved.IsInitialized)
        {
            throw new ArgumentException("EloRatingConfig must be initialized.", nameof(config));
        }

        Config = resolved;
    }

    public EloRatingConfig Config { get; }

    public RatingCalculationResult Calculate(RatingCalculationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        double exponent = (request.SecondPlayerRating.Value - request.FirstPlayerRating.Value) / Config.ScaleFactor;
        double firstExpected = 1.0 / (1.0 + Math.Pow(10.0, exponent));
        double secondExpected = 1.0 - firstExpected;

        (double firstActual, double secondActual) = OutcomeScorers[request.Outcome](request);

        int firstDelta = (int)Math.Round(
            Config.KFactor * (firstActual - firstExpected),
            MidpointRounding.AwayFromZero);
        int secondDelta = (int)Math.Round(
            Config.KFactor * (secondActual - secondExpected),
            MidpointRounding.AwayFromZero);

        return new RatingCalculationResult(firstDelta, secondDelta, firstExpected, secondExpected);
    }

    private static (double First, double Second) ScoreVictory(RatingCalculationRequest request)
    {
        return request.WinnerId.GetValueOrDefault() == request.FirstPlayerId
            ? (1.0, 0.0)
            : (0.0, 1.0);
    }

    private static (double First, double Second) ScoreDraw(RatingCalculationRequest request)
    {
        return (0.5, 0.5);
    }
}
