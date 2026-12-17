using System.Text.Json.Serialization;

using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Tournament.Profiles;

namespace SpaceBattle.Tournament.RatingSystem;

/// <summary>
/// Input context evaluated by <see cref="IAntiWinTradingPolicy"/> for a candidate rated match (HS-10).
/// </summary>
public sealed record AntiWinTradingContext
{
    public AntiWinTradingContext(
        PlayerId firstPlayerId,
        PlayerId secondPlayerId,
        int totalTicks,
        DateTimeOffset occurredAtUtc,
        IReadOnlyList<PlayerRatedMatchEntry> firstPlayerHistory)
    {
        if (firstPlayerId.IsEmpty)
        {
            throw new ArgumentException("FirstPlayerId cannot be empty.", nameof(firstPlayerId));
        }

        if (secondPlayerId.IsEmpty)
        {
            throw new ArgumentException("SecondPlayerId cannot be empty.", nameof(secondPlayerId));
        }

        if (firstPlayerId == secondPlayerId)
        {
            throw new ArgumentException("Participants must be two distinct players.", nameof(secondPlayerId));
        }

        if (totalTicks < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(totalTicks), totalTicks, "TotalTicks cannot be negative.");
        }

        if (occurredAtUtc == default)
        {
            throw new ArgumentException("OccurredAtUtc cannot be default.", nameof(occurredAtUtc));
        }

        ArgumentNullException.ThrowIfNull(firstPlayerHistory);

        PlayerRatedMatchEntry[] copiedHistory = new PlayerRatedMatchEntry[firstPlayerHistory.Count];
        for (int index = 0; index < firstPlayerHistory.Count; index++)
        {
            copiedHistory[index] = firstPlayerHistory[index]
                ?? throw new ArgumentException("FirstPlayerHistory cannot contain null entries.", nameof(firstPlayerHistory));
        }

        FirstPlayerId = firstPlayerId;
        SecondPlayerId = secondPlayerId;
        TotalTicks = totalTicks;
        OccurredAtUtc = occurredAtUtc.ToUniversalTime();
        FirstPlayerHistory = Array.AsReadOnly(copiedHistory);
    }

    public PlayerId FirstPlayerId { get; }

    public PlayerId SecondPlayerId { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int TotalTicks { get; }

    public DateTimeOffset OccurredAtUtc { get; }

    public IReadOnlyList<PlayerRatedMatchEntry> FirstPlayerHistory { get; }
}

/// <summary>
/// Result of anti-win-trading evaluation specifying the damping multiplier applied to rating deltas (HS-10).
/// </summary>
public sealed record AntiWinTradingEvaluation
{
    [JsonConstructor]
    public AntiWinTradingEvaluation(
        double gainMultiplier,
        int recentPairMatchCount,
        bool isShortMatchPenaltyApplied,
        bool isPairFrequencyPenaltyApplied)
    {
        if (!double.IsFinite(gainMultiplier) || gainMultiplier < 0.0 || gainMultiplier > 1.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(gainMultiplier),
                gainMultiplier,
                "GainMultiplier must be a finite number in [0.0, 1.0].");
        }

        if (recentPairMatchCount < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(recentPairMatchCount),
                recentPairMatchCount,
                "RecentPairMatchCount cannot be negative.");
        }

        GainMultiplier = gainMultiplier;
        RecentPairMatchCount = recentPairMatchCount;
        IsShortMatchPenaltyApplied = isShortMatchPenaltyApplied;
        IsPairFrequencyPenaltyApplied = isPairFrequencyPenaltyApplied;
    }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public double GainMultiplier { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int RecentPairMatchCount { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public bool IsShortMatchPenaltyApplied { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public bool IsPairFrequencyPenaltyApplied { get; }

    [JsonIgnore]
    public bool IsDamped => GainMultiplier < 1.0;
}

/// <summary>
/// Strategy interface for damping suspicious rating gains from win-trading or collusion (HS-10).
/// </summary>
public interface IAntiWinTradingPolicy
{
    AntiWinTradingEvaluation Evaluate(AntiWinTradingContext context);
}

/// <summary>
/// Stateless sliding-window policy mitigating win-trading via pair-frequency decay and short-match penalties (HS-10).
/// </summary>
public sealed class SlidingWindowAntiWinTradingPolicy : IAntiWinTradingPolicy
{
    public SlidingWindowAntiWinTradingPolicy(AntiWinTradingConfig? config = null)
    {
        AntiWinTradingConfig resolved = config ?? AntiWinTradingConfig.Default;
        if (!resolved.IsInitialized)
        {
            throw new ArgumentException("AntiWinTradingConfig must be initialized.", nameof(config));
        }

        Config = resolved;
    }

    public AntiWinTradingConfig Config { get; }

    public AntiWinTradingEvaluation Evaluate(AntiWinTradingContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        int recentPairMatches = 0;
        for (int index = 0; index < context.FirstPlayerHistory.Count; index++)
        {
            PlayerRatedMatchEntry entry = context.FirstPlayerHistory[index];
            if (entry.OpponentId != context.SecondPlayerId)
            {
                continue;
            }

            TimeSpan elapsed = entry.OccurredAtUtc <= context.OccurredAtUtc
                ? context.OccurredAtUtc - entry.OccurredAtUtc
                : entry.OccurredAtUtc - context.OccurredAtUtc;

            if (elapsed <= Config.WindowDuration)
            {
                recentPairMatches++;
            }
        }

        double pairMultiplier;
        bool pairFrequencyPenaltyApplied;
        if (recentPairMatches < Config.MaxFullRewardMatchesInWindow)
        {
            pairMultiplier = 1.0;
            pairFrequencyPenaltyApplied = false;
        }
        else if (recentPairMatches >= Config.MaxRewardedMatchesInWindow)
        {
            pairMultiplier = 0.0;
            pairFrequencyPenaltyApplied = true;
        }
        else
        {
            int excessMatchOrdinal = recentPairMatches - Config.MaxFullRewardMatchesInWindow + 1;
            pairMultiplier = Math.Pow(Config.DecayFactorPerExcessMatch, excessMatchOrdinal);
            pairFrequencyPenaltyApplied = true;
        }

        bool shortMatchPenaltyApplied = context.TotalTicks < Config.MinimumCredibleTicks;
        double shortMatchMultiplier = shortMatchPenaltyApplied ? Config.ShortMatchMultiplier : 1.0;
        double combinedMultiplier = pairMultiplier * shortMatchMultiplier;

        return new AntiWinTradingEvaluation(
            combinedMultiplier,
            recentPairMatches,
            shortMatchPenaltyApplied,
            pairFrequencyPenaltyApplied);
    }
}
