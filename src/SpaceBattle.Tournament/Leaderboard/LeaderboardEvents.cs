using System.Text.Json.Serialization;

using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Tournament.Profiles;

namespace SpaceBattle.Tournament.Leaderboard;

/// <summary>
/// Domain event recorded when a player's rating update or deactivation triggers season leaderboard recalculation (Flow 5.2).
/// </summary>
public sealed record LeaderboardRecalculatedEvent : IDomainEvent
{
    [JsonConstructor]
    public LeaderboardRecalculatedEvent(
        Guid eventId,
        DateTimeOffset occurredAtUtc,
        SeasonId seasonId,
        long version,
        PlayerId playerId,
        Rating updatedRating,
        int newRank,
        int totalPlayers,
        bool isDeactivated)
    {
        if (eventId == Guid.Empty)
        {
            throw new ArgumentException("EventId cannot be empty.", nameof(eventId));
        }

        if (occurredAtUtc == default)
        {
            throw new ArgumentException("OccurredAtUtc cannot be default.", nameof(occurredAtUtc));
        }

        if (seasonId.IsEmpty)
        {
            throw new ArgumentException("SeasonId cannot be empty.", nameof(seasonId));
        }

        if (version < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(version), version, "Version must be at least 1.");
        }

        if (playerId.IsEmpty)
        {
            throw new ArgumentException("PlayerId cannot be empty.", nameof(playerId));
        }

        if (!updatedRating.IsInitialized)
        {
            throw new ArgumentException("UpdatedRating must be initialized.", nameof(updatedRating));
        }

        if (newRank < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(newRank), newRank, "NewRank must be at least 1.");
        }

        if (totalPlayers < newRank)
        {
            throw new ArgumentOutOfRangeException(
                nameof(totalPlayers),
                totalPlayers,
                "TotalPlayers cannot be less than NewRank.");
        }

        EventId = eventId;
        OccurredAtUtc = occurredAtUtc.ToUniversalTime();
        SeasonId = seasonId;
        Version = version;
        PlayerId = playerId;
        UpdatedRating = updatedRating;
        NewRank = newRank;
        TotalPlayers = totalPlayers;
        IsDeactivated = isDeactivated;
    }

    public Guid EventId { get; }

    public DateTimeOffset OccurredAtUtc { get; }

    public SeasonId SeasonId { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public long Version { get; }

    public PlayerId PlayerId { get; }

    public Rating UpdatedRating { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int NewRank { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int TotalPlayers { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public bool IsDeactivated { get; }
}

/// <summary>
/// Domain event recorded when an administrator closes a tournament season and final standings are frozen (Flow 5.4).
/// </summary>
public sealed record SeasonClosedEvent : IDomainEvent
{
    [JsonConstructor]
    public SeasonClosedEvent(
        Guid eventId,
        DateTimeOffset occurredAtUtc,
        SeasonId seasonId,
        long finalVersion,
        int totalPlayers,
        PlayerId? championPlayerId,
        Rating? championRating)
    {
        if (eventId == Guid.Empty)
        {
            throw new ArgumentException("EventId cannot be empty.", nameof(eventId));
        }

        if (occurredAtUtc == default)
        {
            throw new ArgumentException("OccurredAtUtc cannot be default.", nameof(occurredAtUtc));
        }

        if (seasonId.IsEmpty)
        {
            throw new ArgumentException("SeasonId cannot be empty.", nameof(seasonId));
        }

        if (finalVersion < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(finalVersion), finalVersion, "FinalVersion must be at least 1.");
        }

        if (totalPlayers < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(totalPlayers), totalPlayers, "TotalPlayers cannot be negative.");
        }

        if (totalPlayers == 0)
        {
            if (championPlayerId is not null)
            {
                throw new ArgumentException("ChampionPlayerId must be null when TotalPlayers is 0.", nameof(championPlayerId));
            }

            if (championRating is not null)
            {
                throw new ArgumentException("ChampionRating must be null when TotalPlayers is 0.", nameof(championRating));
            }
        }
        else
        {
            if (championPlayerId is null || championPlayerId.Value.IsEmpty)
            {
                throw new ArgumentException("ChampionPlayerId is required when TotalPlayers is positive.", nameof(championPlayerId));
            }

            if (championRating is null || !championRating.Value.IsInitialized)
            {
                throw new ArgumentException("ChampionRating is required and must be initialized when TotalPlayers is positive.", nameof(championRating));
            }
        }

        EventId = eventId;
        OccurredAtUtc = occurredAtUtc.ToUniversalTime();
        SeasonId = seasonId;
        FinalVersion = finalVersion;
        TotalPlayers = totalPlayers;
        ChampionPlayerId = championPlayerId;
        ChampionRating = championRating;
    }

    public Guid EventId { get; }

    public DateTimeOffset OccurredAtUtc { get; }

    public SeasonId SeasonId { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public long FinalVersion { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int TotalPlayers { get; }

    public PlayerId? ChampionPlayerId { get; }

    public Rating? ChampionRating { get; }
}
