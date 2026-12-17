using System.Text.Json.Serialization;

using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Tournament.Profiles;

namespace SpaceBattle.Tournament.Leaderboard;

/// <summary>
/// Immutable ranked row inside a season leaderboard snapshot or final standings.
/// </summary>
public sealed record LeaderboardEntry
{
    [JsonConstructor]
    public LeaderboardEntry(
        int rank,
        PlayerId playerId,
        Rating rating,
        bool isDeactivated,
        DateTimeOffset lastUpdatedAtUtc)
    {
        if (rank < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(rank), rank, "Rank must be at least 1.");
        }

        if (playerId.IsEmpty)
        {
            throw new ArgumentException("PlayerId cannot be empty.", nameof(playerId));
        }

        if (!rating.IsInitialized)
        {
            throw new ArgumentException("Rating must be initialized.", nameof(rating));
        }

        if (lastUpdatedAtUtc == default)
        {
            throw new ArgumentException("LastUpdatedAtUtc cannot be default.", nameof(lastUpdatedAtUtc));
        }

        Rank = rank;
        PlayerId = playerId;
        Rating = rating;
        IsDeactivated = isDeactivated;
        LastUpdatedAtUtc = lastUpdatedAtUtc.ToUniversalTime();
    }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int Rank { get; }

    public PlayerId PlayerId { get; }

    public Rating Rating { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public bool IsDeactivated { get; }

    public DateTimeOffset LastUpdatedAtUtc { get; }
}
