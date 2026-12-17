using System.Text.Json.Serialization;

using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.Tournament.Profiles;

/// <summary>
/// Immutable record of a single rated match applied to a player's profile.
/// </summary>
public sealed record PlayerRatedMatchEntry
{
    [JsonConstructor]
    public PlayerRatedMatchEntry(
        SessionId sessionId,
        SeasonId seasonId,
        PlayerId opponentId,
        PlayerMatchOutcome outcome,
        Rating ratingBefore,
        Rating ratingAfter,
        int rawDelta,
        double antiWinTradingMultiplier,
        int totalTicks,
        DateTimeOffset occurredAtUtc)
    {
        if (sessionId.IsEmpty)
        {
            throw new ArgumentException("SessionId cannot be empty.", nameof(sessionId));
        }

        if (seasonId.IsEmpty)
        {
            throw new ArgumentException("SeasonId cannot be empty.", nameof(seasonId));
        }

        if (opponentId.IsEmpty)
        {
            throw new ArgumentException("OpponentId cannot be empty.", nameof(opponentId));
        }

        if (!Enum.IsDefined(outcome))
        {
            throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "PlayerMatchOutcome must be a defined value.");
        }

        if (!ratingBefore.IsInitialized)
        {
            throw new ArgumentException("RatingBefore must be initialized.", nameof(ratingBefore));
        }

        if (!ratingAfter.IsInitialized)
        {
            throw new ArgumentException("RatingAfter must be initialized.", nameof(ratingAfter));
        }

        if (!double.IsFinite(antiWinTradingMultiplier) || antiWinTradingMultiplier < 0.0 || antiWinTradingMultiplier > 1.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(antiWinTradingMultiplier),
                antiWinTradingMultiplier,
                "AntiWinTradingMultiplier must be a finite number in [0.0, 1.0].");
        }

        if (totalTicks < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(totalTicks), totalTicks, "TotalTicks cannot be negative.");
        }

        if (occurredAtUtc == default)
        {
            throw new ArgumentException("OccurredAtUtc cannot be default.", nameof(occurredAtUtc));
        }

        SessionId = sessionId;
        SeasonId = seasonId;
        OpponentId = opponentId;
        Outcome = outcome;
        RatingBefore = ratingBefore;
        RatingAfter = ratingAfter;
        RawDelta = rawDelta;
        AntiWinTradingMultiplier = antiWinTradingMultiplier;
        TotalTicks = totalTicks;
        OccurredAtUtc = occurredAtUtc.ToUniversalTime();
    }

    public SessionId SessionId { get; }

    public SeasonId SeasonId { get; }

    public PlayerId OpponentId { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public PlayerMatchOutcome Outcome { get; }

    public Rating RatingBefore { get; }

    public Rating RatingAfter { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int RawDelta { get; }

    [JsonIgnore]
    public int AppliedDelta => RatingAfter.Value - RatingBefore.Value;

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public double AntiWinTradingMultiplier { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int TotalTicks { get; }

    public DateTimeOffset OccurredAtUtc { get; }
}
