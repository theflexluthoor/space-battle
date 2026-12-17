using System.Collections.Immutable;
using System.Text.Json.Serialization;

using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.Tournament.Leaderboard;

/// <summary>
/// Immutable CQRS read-model snapshot of a season leaderboard (such as Top-100) published lock-free via Volatile.Read (Flow 5.2, HS-11).
/// </summary>
[JsonConverter(typeof(LeaderboardSnapshotJsonConverter))]
public sealed class LeaderboardSnapshot
{
    private LeaderboardSnapshot(
        SeasonId seasonId,
        SeasonStatus status,
        long version,
        int totalPlayers,
        DateTimeOffset capturedAtUtc,
        ImmutableArray<LeaderboardEntry> entries)
    {
        SeasonId = seasonId;
        Status = status;
        Version = version;
        TotalPlayers = totalPlayers;
        CapturedAtUtc = capturedAtUtc;
        Entries = entries;
    }

    public SeasonId SeasonId { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public SeasonStatus Status { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public long Version { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int TotalPlayers { get; }

    public DateTimeOffset CapturedAtUtc { get; }

    public ImmutableArray<LeaderboardEntry> Entries { get; }

    public static DomainResult<LeaderboardSnapshot> Restore(
        SeasonId seasonId,
        SeasonStatus status,
        long version,
        int totalPlayers,
        DateTimeOffset capturedAtUtc,
        IReadOnlyList<LeaderboardEntry>? entries)
    {
        if (seasonId.IsEmpty)
        {
            return DomainResult.Failure<LeaderboardSnapshot>(
                "LeaderboardSnapshot.EmptySeasonId",
                "SeasonId cannot be empty.");
        }

        if (!Enum.IsDefined(status))
        {
            return DomainResult.Failure<LeaderboardSnapshot>(
                "LeaderboardSnapshot.InvalidStatus",
                "SeasonStatus must be a defined value.");
        }

        if (version < 0)
        {
            return DomainResult.Failure<LeaderboardSnapshot>(
                "LeaderboardSnapshot.NegativeVersion",
                "Version cannot be negative.");
        }

        if (capturedAtUtc == default)
        {
            return DomainResult.Failure<LeaderboardSnapshot>(
                "LeaderboardSnapshot.InvalidTimestamp",
                "CapturedAtUtc cannot be default.");
        }

        if (entries is null)
        {
            return DomainResult.Failure<LeaderboardSnapshot>(
                "LeaderboardSnapshot.MissingEntries",
                "Entries cannot be null.");
        }

        if (totalPlayers < entries.Count)
        {
            return DomainResult.Failure<LeaderboardSnapshot>(
                "LeaderboardSnapshot.InvalidTotalPlayers",
                "TotalPlayers cannot be less than the number of entries in the snapshot.");
        }

        DomainResult<ImmutableArray<LeaderboardEntry>> validatedEntries = ValidateCanonicalEntries(entries);
        if (validatedEntries.IsFailure)
        {
            return DomainResult.Failure<LeaderboardSnapshot>(validatedEntries.Error);
        }

        return DomainResult.Success(new LeaderboardSnapshot(
            seasonId,
            status,
            version,
            totalPlayers,
            capturedAtUtc.ToUniversalTime(),
            validatedEntries.Value));
    }

    internal static LeaderboardSnapshot CreateVerified(
        SeasonId seasonId,
        SeasonStatus status,
        long version,
        int totalPlayers,
        DateTimeOffset capturedAtUtc,
        ImmutableArray<LeaderboardEntry> entries)
    {
        return new LeaderboardSnapshot(
            seasonId,
            status,
            version,
            totalPlayers,
            capturedAtUtc,
            entries);
    }

    internal static DomainResult<ImmutableArray<LeaderboardEntry>> ValidateCanonicalEntries(
        IReadOnlyList<LeaderboardEntry> entries)
    {
        ImmutableArray<LeaderboardEntry>.Builder builder = ImmutableArray.CreateBuilder<LeaderboardEntry>(entries.Count);
        HashSet<PlayerId> seenPlayers = [];
        LeaderboardEntry? previous = null;

        for (int index = 0; index < entries.Count; index++)
        {
            LeaderboardEntry? entry = entries[index];
            if (entry is null)
            {
                return DomainResult.Failure<ImmutableArray<LeaderboardEntry>>(
                    "Leaderboard.NullEntry",
                    "Leaderboard entries cannot contain null elements.");
            }

            int expectedRank = index + 1;
            if (entry.Rank != expectedRank)
            {
                return DomainResult.Failure<ImmutableArray<LeaderboardEntry>>(
                    "Leaderboard.NonContiguousRank",
                    $"Expected rank {expectedRank} at position {index}, but found {entry.Rank}.");
            }

            if (!seenPlayers.Add(entry.PlayerId))
            {
                return DomainResult.Failure<ImmutableArray<LeaderboardEntry>>(
                    "Leaderboard.DuplicatePlayer",
                    $"Duplicate PlayerId '{entry.PlayerId}' found in leaderboard entries.");
            }

            if (previous is not null && !IsCanonicalOrder(previous, entry))
            {
                return DomainResult.Failure<ImmutableArray<LeaderboardEntry>>(
                    "Leaderboard.InvalidOrdering",
                    "Leaderboard entries must be ordered by Rating DESC, then PlayerId ASC.");
            }

            previous = entry;
            builder.Add(entry);
        }

        return DomainResult.Success(builder.MoveToImmutable());
    }

    private static bool IsCanonicalOrder(LeaderboardEntry higher, LeaderboardEntry lower)
    {
        if (higher.Rating.Value > lower.Rating.Value)
        {
            return true;
        }

        return higher.Rating.Value == lower.Rating.Value && higher.PlayerId < lower.PlayerId;
    }
}
