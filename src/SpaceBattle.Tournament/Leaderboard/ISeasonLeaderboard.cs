using System.Collections.Immutable;

using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;
using SpaceBattle.Tournament.Profiles;

namespace SpaceBattle.Tournament.Leaderboard;

/// <summary>
/// Port defining seasonal leaderboard operations shared by the single-threaded aggregate and its deadlock-free proxy (LSP).
/// </summary>
public interface ISeasonLeaderboard
{
    const int TopLeaderboardLimit = 100;

    SeasonId SeasonId { get; }

    SeasonStatus Status { get; }

    long Version { get; }

    DomainResult<LeaderboardRecalculatedEvent> UpsertPlayerRating(
        PlayerId playerId,
        Rating rating,
        DateTimeOffset occurredAtUtc,
        Guid? eventId = null);

    DomainResult<LeaderboardRecalculatedEvent> FreezeDeactivatedPlayer(
        PlayerId playerId,
        Rating frozenRating,
        DateTimeOffset occurredAtUtc,
        Guid? eventId = null);

    LeaderboardSnapshot GetTop100Snapshot();

    ImmutableArray<LeaderboardEntry> GetTop(int count);

    ImmutableArray<LeaderboardEntry> GetAllEntries();

    LeaderboardEntry? FindPlayerEntry(PlayerId playerId);

    DomainResult<SeasonFinalStandings> CloseSeason(
        SeasonId seasonId,
        DateTimeOffset closedAtUtc,
        Guid? eventId = null);

    SeasonFinalStandings? GetFinalStandings();

    IReadOnlyList<IDomainEvent> DrainDomainEvents();
}
