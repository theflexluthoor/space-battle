using System.Text.Json.Serialization;

using SpaceBattle.Contracts.Results;

namespace SpaceBattle.Tournament.RatingSystem;

/// <summary>
/// Immutable configuration parameters for <see cref="EloRatingCalculator"/>.
/// </summary>
[JsonConverter(typeof(EloRatingConfigJsonConverter))]
public readonly record struct EloRatingConfig
{
    public const int DefaultKFactor = 32;

    public const double DefaultScaleFactor = 400.0;

    private EloRatingConfig(int kFactor, double scaleFactor)
    {
        KFactor = kFactor;
        ScaleFactor = scaleFactor;
    }

    public static EloRatingConfig Default => new(DefaultKFactor, DefaultScaleFactor);

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int KFactor { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public double ScaleFactor { get; }

    [JsonIgnore]
    public bool IsInitialized => KFactor > 0;

    public static DomainResult<EloRatingConfig> Create(int kFactor, double scaleFactor)
    {
        if (kFactor <= 0)
        {
            return DomainResult.Failure<EloRatingConfig>(
                "EloRatingConfig.InvalidKFactor",
                "KFactor must be a strictly positive integer.");
        }

        if (!double.IsFinite(scaleFactor) || scaleFactor <= 0.0)
        {
            return DomainResult.Failure<EloRatingConfig>(
                "EloRatingConfig.InvalidScaleFactor",
                "ScaleFactor must be a strictly positive finite number.");
        }

        return DomainResult.Success(new EloRatingConfig(kFactor, scaleFactor));
    }
}
