using System.Text.Json.Serialization;

using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.Tournament.Profiles;

/// <summary>
/// Immutable CQRS read model summarizing a player's rated match history and current rating status.
/// </summary>
[JsonConverter(typeof(PlayerRatedMatchHistoryJsonConverter))]
public sealed class PlayerRatedMatchHistory
{
    private PlayerRatedMatchHistory(
        PlayerId playerId,
        Rating currentRating,
        PlayerProfileStatus status,
        Rating? frozenRating,
        IReadOnlyList<PlayerRatedMatchEntry> entries,
        int wins,
        int losses,
        int draws)
    {
        PlayerId = playerId;
        CurrentRating = currentRating;
        Status = status;
        FrozenRating = frozenRating;
        Entries = entries;
        Wins = wins;
        Losses = losses;
        Draws = draws;
    }

    public PlayerId PlayerId { get; }

    public Rating CurrentRating { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public PlayerProfileStatus Status { get; }

    public Rating? FrozenRating { get; }

    public IReadOnlyList<PlayerRatedMatchEntry> Entries { get; }

    [JsonIgnore]
    public int TotalMatches => Entries.Count;

    [JsonIgnore]
    public int Wins { get; }

    [JsonIgnore]
    public int Losses { get; }

    [JsonIgnore]
    public int Draws { get; }

    public static PlayerRatedMatchHistory FromProfile(PlayerProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        return CreateVerified(
            profile.PlayerId,
            profile.CurrentRating,
            profile.Status,
            profile.FrozenRating,
            profile.MatchHistory);
    }

    public static DomainResult<PlayerRatedMatchHistory> Restore(
        PlayerId playerId,
        Rating currentRating,
        PlayerProfileStatus status,
        Rating? frozenRating,
        IReadOnlyList<PlayerRatedMatchEntry>? entries)
    {
        if (playerId.IsEmpty)
        {
            return DomainResult.Failure<PlayerRatedMatchHistory>(
                "PlayerRatedMatchHistory.EmptyPlayerId",
                "PlayerId cannot be empty.");
        }

        if (!currentRating.IsInitialized)
        {
            return DomainResult.Failure<PlayerRatedMatchHistory>(
                "PlayerRatedMatchHistory.InvalidCurrentRating",
                "CurrentRating must be initialized.");
        }

        if (!Enum.IsDefined(status))
        {
            return DomainResult.Failure<PlayerRatedMatchHistory>(
                "PlayerRatedMatchHistory.InvalidStatus",
                "PlayerProfileStatus must be a defined value.");
        }

        if (status == PlayerProfileStatus.Deactivated)
        {
            if (frozenRating is null || !frozenRating.Value.IsInitialized || frozenRating.Value != currentRating)
            {
                return DomainResult.Failure<PlayerRatedMatchHistory>(
                    "PlayerRatedMatchHistory.InvalidFrozenRating",
                    "A deactivated match history must include FrozenRating equal to CurrentRating.");
            }
        }
        else if (frozenRating is not null)
        {
            return DomainResult.Failure<PlayerRatedMatchHistory>(
                "PlayerRatedMatchHistory.UnexpectedFrozenRating",
                "Only deactivated profiles may have a FrozenRating.");
        }

        if (entries is null)
        {
            return DomainResult.Failure<PlayerRatedMatchHistory>(
                "PlayerRatedMatchHistory.MissingEntries",
                "Entries cannot be null.");
        }

        HashSet<SessionId> seenSessions = [];
        foreach (PlayerRatedMatchEntry? entry in entries)
        {
            if (entry is null)
            {
                return DomainResult.Failure<PlayerRatedMatchHistory>(
                    "PlayerRatedMatchHistory.NullEntry",
                    "Entries cannot contain null items.");
            }

            if (entry.OpponentId == playerId)
            {
                return DomainResult.Failure<PlayerRatedMatchHistory>(
                    "PlayerRatedMatchHistory.SelfOpponent",
                    "Match history cannot contain a match against the same player.");
            }

            if (!seenSessions.Add(entry.SessionId))
            {
                return DomainResult.Failure<PlayerRatedMatchHistory>(
                    "PlayerRatedMatchHistory.DuplicateSession",
                    $"Match history contains duplicate SessionId '{entry.SessionId}'.");
            }
        }

        return DomainResult.Success(CreateVerified(playerId, currentRating, status, frozenRating, entries));
    }

    private static PlayerRatedMatchHistory CreateVerified(
        PlayerId playerId,
        Rating currentRating,
        PlayerProfileStatus status,
        Rating? frozenRating,
        IReadOnlyList<PlayerRatedMatchEntry> entries)
    {
        PlayerRatedMatchEntry[] ordered = entries
            .OrderBy(static entry => entry.OccurredAtUtc)
            .ThenBy(static entry => entry.SessionId)
            .ToArray();

        int wins = ordered.Count(static entry => entry.Outcome == PlayerMatchOutcome.Win);
        int losses = ordered.Count(static entry => entry.Outcome == PlayerMatchOutcome.Loss);
        int draws = ordered.Count(static entry => entry.Outcome == PlayerMatchOutcome.Draw);

        return new PlayerRatedMatchHistory(
            playerId,
            currentRating,
            status,
            frozenRating,
            Array.AsReadOnly(ordered),
            wins,
            losses,
            draws);
    }
}
