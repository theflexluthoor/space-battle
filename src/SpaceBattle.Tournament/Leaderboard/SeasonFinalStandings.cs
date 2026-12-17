using System.Collections.Immutable;
using System.Text.Json.Serialization;

using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.Tournament.Leaderboard;

/// <summary>
/// Immutable Memento/Snapshot capturing the final, permanently fixed standings of a closed tournament season (Flow 5.4).
/// </summary>
[JsonConverter(typeof(SeasonFinalStandingsJsonConverter))]
public sealed class SeasonFinalStandings
{
    private SeasonFinalStandings(
        SeasonId seasonId,
        long finalVersion,
        DateTimeOffset closedAtUtc,
        ImmutableArray<LeaderboardEntry> standings,
        int deactivatedPlayersCount)
    {
        SeasonId = seasonId;
        FinalVersion = finalVersion;
        ClosedAtUtc = closedAtUtc;
        Standings = standings;
        DeactivatedPlayersCount = deactivatedPlayersCount;
    }

    public SeasonId SeasonId { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public long FinalVersion { get; }

    public DateTimeOffset ClosedAtUtc { get; }

    public ImmutableArray<LeaderboardEntry> Standings { get; }

    [JsonIgnore]
    public int TotalPlayers => Standings.Length;

    [JsonIgnore]
    public int DeactivatedPlayersCount { get; }

    public static DomainResult<SeasonFinalStandings> Restore(
        SeasonId seasonId,
        long finalVersion,
        DateTimeOffset closedAtUtc,
        IReadOnlyList<LeaderboardEntry>? standings)
    {
        if (seasonId.IsEmpty)
        {
            return DomainResult.Failure<SeasonFinalStandings>(
                "SeasonFinalStandings.EmptySeasonId",
                "SeasonId cannot be empty.");
        }

        if (finalVersion < 1)
        {
            return DomainResult.Failure<SeasonFinalStandings>(
                "SeasonFinalStandings.InvalidFinalVersion",
                "FinalVersion must be at least 1 for a closed season.");
        }

        if (closedAtUtc == default)
        {
            return DomainResult.Failure<SeasonFinalStandings>(
                "SeasonFinalStandings.InvalidTimestamp",
                "ClosedAtUtc cannot be default.");
        }

        if (standings is null)
        {
            return DomainResult.Failure<SeasonFinalStandings>(
                "SeasonFinalStandings.MissingStandings",
                "Standings cannot be null.");
        }

        DomainResult<ImmutableArray<LeaderboardEntry>> validated = LeaderboardSnapshot.ValidateCanonicalEntries(standings);
        if (validated.IsFailure)
        {
            return DomainResult.Failure<SeasonFinalStandings>(validated.Error);
        }

        return DomainResult.Success(CreateVerified(
            seasonId,
            finalVersion,
            closedAtUtc.ToUniversalTime(),
            validated.Value));
    }

    internal static SeasonFinalStandings CreateVerified(
        SeasonId seasonId,
        long finalVersion,
        DateTimeOffset closedAtUtc,
        ImmutableArray<LeaderboardEntry> standings)
    {
        int deactivatedCount = 0;
        for (int index = 0; index < standings.Length; index++)
        {
            if (standings[index].IsDeactivated)
            {
                deactivatedCount++;
            }
        }

        return new SeasonFinalStandings(
            seasonId,
            finalVersion,
            closedAtUtc,
            standings,
            deactivatedCount);
    }
}
