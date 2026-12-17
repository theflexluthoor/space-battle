using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;
using SpaceBattle.Tournament.Profiles;

namespace SpaceBattle.Tournament.Leaderboard;

/// <summary>
/// Stateless polymorphic states for <see cref="SeasonLeaderboard"/> eliminating switches over <see cref="SeasonStatus"/>.
/// </summary>
internal static class SeasonLeaderboardStates
{
    internal static readonly ISeasonLeaderboardState Open = new OpenSeasonLeaderboardState();

    internal static readonly ISeasonLeaderboardState Closed = new ClosedSeasonLeaderboardState();

    private sealed class OpenSeasonLeaderboardState : ISeasonLeaderboardState
    {
        public SeasonStatus Status => SeasonStatus.Open;

        public DomainResult<LeaderboardRecalculatedEvent> UpsertPlayerRating(
            SeasonLeaderboard leaderboard,
            PlayerId playerId,
            Rating rating,
            DateTimeOffset occurredAtUtc,
            Guid eventId)
        {
            return leaderboard.CommitPlayerRating(playerId, rating, occurredAtUtc, eventId);
        }

        public DomainResult<LeaderboardRecalculatedEvent> FreezeDeactivatedPlayer(
            SeasonLeaderboard leaderboard,
            PlayerId playerId,
            Rating frozenRating,
            DateTimeOffset occurredAtUtc,
            Guid eventId)
        {
            return leaderboard.CommitPlayerDeactivation(playerId, frozenRating, occurredAtUtc, eventId);
        }

        public DomainResult<SeasonFinalStandings> CloseSeason(
            SeasonLeaderboard leaderboard,
            SeasonId seasonId,
            DateTimeOffset closedAtUtc,
            Guid eventId)
        {
            return leaderboard.CommitSeasonClosure(seasonId, closedAtUtc, eventId);
        }
    }

    private sealed class ClosedSeasonLeaderboardState : ISeasonLeaderboardState
    {
        public SeasonStatus Status => SeasonStatus.Closed;

        public DomainResult<LeaderboardRecalculatedEvent> UpsertPlayerRating(
            SeasonLeaderboard leaderboard,
            PlayerId playerId,
            Rating rating,
            DateTimeOffset occurredAtUtc,
            Guid eventId)
        {
            return DomainResult.Failure<LeaderboardRecalculatedEvent>(
                "SeasonLeaderboard.SeasonClosed",
                $"Season '{leaderboard.SeasonId}' is closed and no longer accepts rating updates.");
        }

        public DomainResult<LeaderboardRecalculatedEvent> FreezeDeactivatedPlayer(
            SeasonLeaderboard leaderboard,
            PlayerId playerId,
            Rating frozenRating,
            DateTimeOffset occurredAtUtc,
            Guid eventId)
        {
            return DomainResult.Failure<LeaderboardRecalculatedEvent>(
                "SeasonLeaderboard.SeasonClosed",
                $"Season '{leaderboard.SeasonId}' is closed and no longer accepts deactivation updates.");
        }

        public DomainResult<SeasonFinalStandings> CloseSeason(
            SeasonLeaderboard leaderboard,
            SeasonId seasonId,
            DateTimeOffset closedAtUtc,
            Guid eventId)
        {
            return DomainResult.Failure<SeasonFinalStandings>(
                "SeasonLeaderboard.AlreadyClosed",
                $"Season '{leaderboard.SeasonId}' has already been closed.");
        }
    }
}
