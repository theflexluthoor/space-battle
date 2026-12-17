using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;
using SpaceBattle.Tournament.Profiles;

namespace SpaceBattle.Tournament.Leaderboard;

/// <summary>
/// Polymorphic State Pattern contract for <see cref="SeasonLeaderboard"/> lifecycle transitions (<c>Open</c> vs <c>Closed</c>).
/// </summary>
internal interface ISeasonLeaderboardState
{
    SeasonStatus Status { get; }

    DomainResult<LeaderboardRecalculatedEvent> UpsertPlayerRating(
        SeasonLeaderboard leaderboard,
        PlayerId playerId,
        Rating rating,
        DateTimeOffset occurredAtUtc,
        Guid eventId);

    DomainResult<LeaderboardRecalculatedEvent> FreezeDeactivatedPlayer(
        SeasonLeaderboard leaderboard,
        PlayerId playerId,
        Rating frozenRating,
        DateTimeOffset occurredAtUtc,
        Guid eventId);

    DomainResult<SeasonFinalStandings> CloseSeason(
        SeasonLeaderboard leaderboard,
        SeasonId seasonId,
        DateTimeOffset closedAtUtc,
        Guid eventId);
}
