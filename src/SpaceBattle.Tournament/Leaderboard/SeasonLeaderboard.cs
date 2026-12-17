using System.Collections.Immutable;

using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;
using SpaceBattle.Tournament.Profiles;

namespace SpaceBattle.Tournament.Leaderboard;

/// <summary>
/// Pure single-threaded aggregate root managing a tournament season's deterministic leaderboard and closure (Flows 5.2, 5.4).
/// Contains zero synchronization primitives (SRP); thread safety is delegated to <see cref="DeadlockFreeLeaderboardProxy"/>.
/// </summary>
public sealed class SeasonLeaderboard : ISeasonLeaderboard
{
    private readonly Dictionary<PlayerId, PlayerStandingRecord> _players = [];
    private readonly Dictionary<PlayerId, LeaderboardEntry> _entryByPlayerId = [];
    private readonly List<IDomainEvent> _domainEvents = [];
    private ISeasonLeaderboardState _state = SeasonLeaderboardStates.Open;
    private ImmutableArray<LeaderboardEntry> _rankedEntries = ImmutableArray<LeaderboardEntry>.Empty;
    private LeaderboardSnapshot _top100Snapshot;
    private SeasonFinalStandings? _finalStandings;

    private SeasonLeaderboard(SeasonId seasonId, DateTimeOffset openedAtUtc)
    {
        SeasonId = seasonId;
        OpenedAtUtc = openedAtUtc;
        _top100Snapshot = LeaderboardSnapshot.CreateVerified(
            seasonId,
            SeasonStatus.Open,
            version: 0,
            totalPlayers: 0,
            openedAtUtc,
            ImmutableArray<LeaderboardEntry>.Empty);
    }

    public SeasonId SeasonId { get; }

    public DateTimeOffset OpenedAtUtc { get; }

    public SeasonStatus Status => _state.Status;

    public long Version { get; private set; }

    public IReadOnlyList<IDomainEvent> DomainEvents => Array.AsReadOnly(_domainEvents.ToArray());

    public static DomainResult<SeasonLeaderboard> Create(SeasonId seasonId, DateTimeOffset openedAtUtc)
    {
        if (seasonId.IsEmpty)
        {
            return DomainResult.Failure<SeasonLeaderboard>(
                "SeasonLeaderboard.EmptySeasonId",
                "SeasonId cannot be empty.");
        }

        if (openedAtUtc == default)
        {
            return DomainResult.Failure<SeasonLeaderboard>(
                "SeasonLeaderboard.InvalidTimestamp",
                "OpenedAtUtc cannot be default.");
        }

        return DomainResult.Success(new SeasonLeaderboard(seasonId, openedAtUtc.ToUniversalTime()));
    }

    public DomainResult<LeaderboardRecalculatedEvent> UpsertPlayerRating(
        PlayerId playerId,
        Rating rating,
        DateTimeOffset occurredAtUtc,
        Guid? eventId = null)
    {
        DomainResult<Guid> validation = ValidatePlayerMutationInputs(playerId, rating, occurredAtUtc, eventId);
        if (validation.IsFailure)
        {
            return DomainResult.Failure<LeaderboardRecalculatedEvent>(validation.Error);
        }

        return _state.UpsertPlayerRating(
            this,
            playerId,
            rating,
            occurredAtUtc.ToUniversalTime(),
            validation.Value);
    }

    public DomainResult<LeaderboardRecalculatedEvent> FreezeDeactivatedPlayer(
        PlayerId playerId,
        Rating frozenRating,
        DateTimeOffset occurredAtUtc,
        Guid? eventId = null)
    {
        DomainResult<Guid> validation = ValidatePlayerMutationInputs(playerId, frozenRating, occurredAtUtc, eventId);
        if (validation.IsFailure)
        {
            return DomainResult.Failure<LeaderboardRecalculatedEvent>(validation.Error);
        }

        return _state.FreezeDeactivatedPlayer(
            this,
            playerId,
            frozenRating,
            occurredAtUtc.ToUniversalTime(),
            validation.Value);
    }

    public LeaderboardSnapshot GetTop100Snapshot()
    {
        return _top100Snapshot;
    }

    public ImmutableArray<LeaderboardEntry> GetTop(int count)
    {
        if (count <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(count), count, "Count must be strictly positive.");
        }

        return count >= _rankedEntries.Length
            ? _rankedEntries
            : _rankedEntries.AsSpan(0, count).ToImmutableArray();
    }

    public ImmutableArray<LeaderboardEntry> GetAllEntries()
    {
        return _rankedEntries;
    }

    public LeaderboardEntry? FindPlayerEntry(PlayerId playerId)
    {
        if (playerId.IsEmpty)
        {
            throw new ArgumentException("PlayerId cannot be empty.", nameof(playerId));
        }

        return _entryByPlayerId.GetValueOrDefault(playerId);
    }

    public DomainResult<SeasonFinalStandings> CloseSeason(
        SeasonId seasonId,
        DateTimeOffset closedAtUtc,
        Guid? eventId = null)
    {
        if (seasonId.IsEmpty)
        {
            return DomainResult.Failure<SeasonFinalStandings>(
                "SeasonLeaderboard.EmptySeasonId",
                "SeasonId cannot be empty.");
        }

        if (closedAtUtc == default)
        {
            return DomainResult.Failure<SeasonFinalStandings>(
                "SeasonLeaderboard.InvalidTimestamp",
                "ClosedAtUtc cannot be default.");
        }

        DomainResult<Guid> resolvedEventId = ResolveEventId(eventId);
        if (resolvedEventId.IsFailure)
        {
            return DomainResult.Failure<SeasonFinalStandings>(resolvedEventId.Error);
        }

        return _state.CloseSeason(this, seasonId, closedAtUtc.ToUniversalTime(), resolvedEventId.Value);
    }

    public SeasonFinalStandings? GetFinalStandings()
    {
        return _finalStandings;
    }

    public IReadOnlyList<IDomainEvent> DrainDomainEvents()
    {
        if (_domainEvents.Count == 0)
        {
            return Array.AsReadOnly(Array.Empty<IDomainEvent>());
        }

        IDomainEvent[] drained = _domainEvents.ToArray();
        _domainEvents.Clear();
        return Array.AsReadOnly(drained);
    }

    internal DomainResult<LeaderboardRecalculatedEvent> CommitPlayerRating(
        PlayerId playerId,
        Rating rating,
        DateTimeOffset occurredAtUtc,
        Guid eventId)
    {
        if (_players.TryGetValue(playerId, out PlayerStandingRecord existing) && existing.IsDeactivated)
        {
            return DomainResult.Failure<LeaderboardRecalculatedEvent>(
                "SeasonLeaderboard.PlayerRatingFrozen",
                $"Player '{playerId}' is deactivated and their rating is frozen in season '{SeasonId}'.");
        }

        _players[playerId] = new PlayerStandingRecord(rating, IsDeactivated: false, occurredAtUtc);
        Version++;
        RebuildRankedSnapshots(occurredAtUtc);

        LeaderboardEntry entry = _entryByPlayerId[playerId];
        LeaderboardRecalculatedEvent recalculatedEvent = new(
            eventId,
            occurredAtUtc,
            SeasonId,
            Version,
            playerId,
            rating,
            entry.Rank,
            _rankedEntries.Length,
            isDeactivated: false);
        _domainEvents.Add(recalculatedEvent);

        return DomainResult.Success(recalculatedEvent);
    }

    internal DomainResult<LeaderboardRecalculatedEvent> CommitPlayerDeactivation(
        PlayerId playerId,
        Rating frozenRating,
        DateTimeOffset occurredAtUtc,
        Guid eventId)
    {
        if (_players.TryGetValue(playerId, out PlayerStandingRecord existing) && existing.IsDeactivated)
        {
            return DomainResult.Failure<LeaderboardRecalculatedEvent>(
                "SeasonLeaderboard.PlayerAlreadyDeactivated",
                $"Player '{playerId}' is already deactivated in season '{SeasonId}'.");
        }

        _players[playerId] = new PlayerStandingRecord(frozenRating, IsDeactivated: true, occurredAtUtc);
        Version++;
        RebuildRankedSnapshots(occurredAtUtc);

        LeaderboardEntry entry = _entryByPlayerId[playerId];
        LeaderboardRecalculatedEvent recalculatedEvent = new(
            eventId,
            occurredAtUtc,
            SeasonId,
            Version,
            playerId,
            frozenRating,
            entry.Rank,
            _rankedEntries.Length,
            isDeactivated: true);
        _domainEvents.Add(recalculatedEvent);

        return DomainResult.Success(recalculatedEvent);
    }

    internal DomainResult<SeasonFinalStandings> CommitSeasonClosure(
        SeasonId seasonId,
        DateTimeOffset closedAtUtc,
        Guid eventId)
    {
        if (seasonId != SeasonId)
        {
            return DomainResult.Failure<SeasonFinalStandings>(
                "SeasonLeaderboard.SeasonMismatch",
                $"Cannot close season '{seasonId}' on leaderboard belonging to season '{SeasonId}'.");
        }

        _state = SeasonLeaderboardStates.Closed;
        Version++;

        ImmutableArray<LeaderboardEntry> top100Entries = SliceTop100(_rankedEntries);
        _top100Snapshot = LeaderboardSnapshot.CreateVerified(
            SeasonId,
            SeasonStatus.Closed,
            Version,
            _rankedEntries.Length,
            closedAtUtc,
            top100Entries);

        _finalStandings = SeasonFinalStandings.CreateVerified(
            SeasonId,
            Version,
            closedAtUtc,
            _rankedEntries);

        PlayerId? championPlayerId = _rankedEntries.Length > 0 ? _rankedEntries[0].PlayerId : null;
        Rating? championRating = _rankedEntries.Length > 0 ? _rankedEntries[0].Rating : null;

        _domainEvents.Add(new SeasonClosedEvent(
            eventId,
            closedAtUtc,
            SeasonId,
            Version,
            _rankedEntries.Length,
            championPlayerId,
            championRating));

        return DomainResult.Success(_finalStandings);
    }

    private void RebuildRankedSnapshots(DateTimeOffset updatedAtUtc)
    {
        KeyValuePair<PlayerId, PlayerStandingRecord>[] ordered = _players
            .OrderByDescending(static pair => pair.Value.Rating.Value)
            .ThenBy(static pair => pair.Key)
            .ToArray();

        ImmutableArray<LeaderboardEntry>.Builder builder = ImmutableArray.CreateBuilder<LeaderboardEntry>(ordered.Length);
        _entryByPlayerId.Clear();

        for (int index = 0; index < ordered.Length; index++)
        {
            KeyValuePair<PlayerId, PlayerStandingRecord> item = ordered[index];
            LeaderboardEntry entry = new(
                rank: index + 1,
                item.Key,
                item.Value.Rating,
                item.Value.IsDeactivated,
                item.Value.LastUpdatedAtUtc);
            builder.Add(entry);
            _entryByPlayerId[item.Key] = entry;
        }

        _rankedEntries = builder.MoveToImmutable();
        ImmutableArray<LeaderboardEntry> top100Entries = SliceTop100(_rankedEntries);
        _top100Snapshot = LeaderboardSnapshot.CreateVerified(
            SeasonId,
            Status,
            Version,
            _rankedEntries.Length,
            updatedAtUtc,
            top100Entries);
    }

    private static ImmutableArray<LeaderboardEntry> SliceTop100(ImmutableArray<LeaderboardEntry> entries)
    {
        return entries.Length <= ISeasonLeaderboard.TopLeaderboardLimit
            ? entries
            : entries.AsSpan(0, ISeasonLeaderboard.TopLeaderboardLimit).ToImmutableArray();
    }

    private static DomainResult<Guid> ValidatePlayerMutationInputs(
        PlayerId playerId,
        Rating rating,
        DateTimeOffset occurredAtUtc,
        Guid? eventId)
    {
        if (playerId.IsEmpty)
        {
            return DomainResult.Failure<Guid>(
                "SeasonLeaderboard.EmptyPlayerId",
                "PlayerId cannot be empty.");
        }

        if (!rating.IsInitialized)
        {
            return DomainResult.Failure<Guid>(
                "SeasonLeaderboard.InvalidRating",
                "Rating must be initialized.");
        }

        if (occurredAtUtc == default)
        {
            return DomainResult.Failure<Guid>(
                "SeasonLeaderboard.InvalidTimestamp",
                "OccurredAtUtc cannot be default.");
        }

        return ResolveEventId(eventId);
    }

    private static DomainResult<Guid> ResolveEventId(Guid? eventId)
    {
        if (eventId is null)
        {
            return DomainResult.Success(Guid.NewGuid());
        }

        if (eventId.Value == Guid.Empty)
        {
            return DomainResult.Failure<Guid>(
                "SeasonLeaderboard.EmptyEventId",
                "EventId cannot be empty.");
        }

        return DomainResult.Success(eventId.Value);
    }

    private readonly record struct PlayerStandingRecord(
        Rating Rating,
        bool IsDeactivated,
        DateTimeOffset LastUpdatedAtUtc);
}
