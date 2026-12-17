using System.Text.Json.Serialization;

using SpaceBattle.Contracts.Results;

namespace SpaceBattle.Tournament.RatingSystem;

/// <summary>
/// Immutable configuration for <see cref="SlidingWindowAntiWinTradingPolicy"/> (Hot Spot HS-10).
/// </summary>
[JsonConverter(typeof(AntiWinTradingConfigJsonConverter))]
public readonly record struct AntiWinTradingConfig
{
    public const int DefaultMaxFullRewardMatchesInWindow = 3;

    public const int DefaultMaxRewardedMatchesInWindow = 6;

    public const double DefaultDecayFactorPerExcessMatch = 0.5;

    public const int DefaultMinimumCredibleTicks = 10;

    public const double DefaultShortMatchMultiplier = 0.0;

    private AntiWinTradingConfig(
        TimeSpan windowDuration,
        int maxFullRewardMatchesInWindow,
        int maxRewardedMatchesInWindow,
        double decayFactorPerExcessMatch,
        int minimumCredibleTicks,
        double shortMatchMultiplier)
    {
        WindowDuration = windowDuration;
        MaxFullRewardMatchesInWindow = maxFullRewardMatchesInWindow;
        MaxRewardedMatchesInWindow = maxRewardedMatchesInWindow;
        DecayFactorPerExcessMatch = decayFactorPerExcessMatch;
        MinimumCredibleTicks = minimumCredibleTicks;
        ShortMatchMultiplier = shortMatchMultiplier;
    }

    public static AntiWinTradingConfig Default => new(
        TimeSpan.FromHours(1),
        DefaultMaxFullRewardMatchesInWindow,
        DefaultMaxRewardedMatchesInWindow,
        DefaultDecayFactorPerExcessMatch,
        DefaultMinimumCredibleTicks,
        DefaultShortMatchMultiplier);

    public TimeSpan WindowDuration { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int MaxFullRewardMatchesInWindow { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int MaxRewardedMatchesInWindow { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public double DecayFactorPerExcessMatch { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int MinimumCredibleTicks { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public double ShortMatchMultiplier { get; }

    [JsonIgnore]
    public bool IsInitialized => WindowDuration > TimeSpan.Zero;

    public static DomainResult<AntiWinTradingConfig> Create(
        TimeSpan windowDuration,
        int maxFullRewardMatchesInWindow,
        int maxRewardedMatchesInWindow,
        double decayFactorPerExcessMatch,
        int minimumCredibleTicks,
        double shortMatchMultiplier)
    {
        if (windowDuration <= TimeSpan.Zero)
        {
            return DomainResult.Failure<AntiWinTradingConfig>(
                "AntiWinTradingConfig.InvalidWindowDuration",
                "WindowDuration must be strictly positive.");
        }

        if (maxFullRewardMatchesInWindow < 1)
        {
            return DomainResult.Failure<AntiWinTradingConfig>(
                "AntiWinTradingConfig.InvalidMaxFullRewardMatches",
                "MaxFullRewardMatchesInWindow must be at least 1.");
        }

        if (maxRewardedMatchesInWindow < maxFullRewardMatchesInWindow)
        {
            return DomainResult.Failure<AntiWinTradingConfig>(
                "AntiWinTradingConfig.InvalidMaxRewardedMatches",
                "MaxRewardedMatchesInWindow must be greater than or equal to MaxFullRewardMatchesInWindow.");
        }

        if (!double.IsFinite(decayFactorPerExcessMatch) || decayFactorPerExcessMatch <= 0.0 || decayFactorPerExcessMatch >= 1.0)
        {
            return DomainResult.Failure<AntiWinTradingConfig>(
                "AntiWinTradingConfig.InvalidDecayFactor",
                "DecayFactorPerExcessMatch must be a finite number strictly inside (0.0, 1.0).");
        }

        if (minimumCredibleTicks < 1)
        {
            return DomainResult.Failure<AntiWinTradingConfig>(
                "AntiWinTradingConfig.InvalidMinimumCredibleTicks",
                "MinimumCredibleTicks must be at least 1.");
        }

        if (!double.IsFinite(shortMatchMultiplier) || shortMatchMultiplier < 0.0 || shortMatchMultiplier >= 1.0)
        {
            return DomainResult.Failure<AntiWinTradingConfig>(
                "AntiWinTradingConfig.InvalidShortMatchMultiplier",
                "ShortMatchMultiplier must be a finite number in [0.0, 1.0).");
        }

        return DomainResult.Success(new AntiWinTradingConfig(
            windowDuration,
            maxFullRewardMatchesInWindow,
            maxRewardedMatchesInWindow,
            decayFactorPerExcessMatch,
            minimumCredibleTicks,
            shortMatchMultiplier));
    }
}
