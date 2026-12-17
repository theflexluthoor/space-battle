using System.Collections.Immutable;

using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;
using SpaceBattle.Tournament.Analytics;
using SpaceBattle.Tournament.Profiles;

namespace SpaceBattle.Tournament.Leaderboard;

/// <summary>
/// Deadlock-free Synchronization and Caching Proxy over <see cref="ISeasonLeaderboard"/> (Hot Spot HS-11).
/// Provides O(1) lock-free reads via <see cref="Volatile.Read{T}(ref readonly T)"/> over immutable snapshots,
/// flat non-nested <see cref="Lock"/> synchronization for writes, and strictly post-lock invocation of
/// external <see cref="IAnalyticsExporter"/> and <see cref="ILeaderboardEventSink"/> ports.
/// </summary>
public sealed class DeadlockFreeLeaderboardProxy : ISeasonLeaderboard
{
    private readonly ISeasonLeaderboard _inner;
    private readonly SeasonId _seasonId;
    private readonly IAnalyticsExporter? _analyticsExporter;
    private readonly ILeaderboardEventSink? _eventSink;
    private readonly Lock _writeLock = new();
    private CachedReadState _readState;

    public DeadlockFreeLeaderboardProxy(
        ISeasonLeaderboard inner,
        IAnalyticsExporter? analyticsExporter = null,
        ILeaderboardEventSink? eventSink = null)
    {
        ArgumentNullException.ThrowIfNull(inner);

        _inner = inner;
        _seasonId = inner.SeasonId;
        _analyticsExporter = analyticsExporter;
        _eventSink = eventSink;
        _readState = CaptureReadState(inner);
    }

    public SeasonId SeasonId => _seasonId;

    public SeasonStatus Status => Volatile.Read(ref _readState).Top100Snapshot.Status;

    public long Version => Volatile.Read(ref _readState).Top100Snapshot.Version;

    public DomainResult<LeaderboardRecalculatedEvent> UpsertPlayerRating(
        PlayerId playerId,
        Rating rating,
        DateTimeOffset occurredAtUtc,
        Guid? eventId = null)
    {
        return ExecuteRatingMutation(
            inner => inner.UpsertPlayerRating(playerId, rating, occurredAtUtc, eventId));
    }

    public DomainResult<LeaderboardRecalculatedEvent> FreezeDeactivatedPlayer(
        PlayerId playerId,
        Rating frozenRating,
        DateTimeOffset occurredAtUtc,
        Guid? eventId = null)
    {
        return ExecuteRatingMutation(
            inner => inner.FreezeDeactivatedPlayer(playerId, frozenRating, occurredAtUtc, eventId));
    }

    public LeaderboardSnapshot GetTop100Snapshot()
    {
        return Volatile.Read(ref _readState).Top100Snapshot;
    }

    public ImmutableArray<LeaderboardEntry> GetTop(int count)
    {
        if (count <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(count), count, "Count must be strictly positive.");
        }

        ImmutableArray<LeaderboardEntry> allEntries = Volatile.Read(ref _readState).AllEntries;
        return count >= allEntries.Length
            ? allEntries
            : allEntries.AsSpan(0, count).ToImmutableArray();
    }

    public ImmutableArray<LeaderboardEntry> GetAllEntries()
    {
        return Volatile.Read(ref _readState).AllEntries;
    }

    public LeaderboardEntry? FindPlayerEntry(PlayerId playerId)
    {
        if (playerId.IsEmpty)
        {
            throw new ArgumentException("PlayerId cannot be empty.", nameof(playerId));
        }

        return Volatile.Read(ref _readState).EntriesByPlayer.GetValueOrDefault(playerId);
    }

    public DomainResult<SeasonFinalStandings> CloseSeason(
        SeasonId seasonId,
        DateTimeOffset closedAtUtc,
        Guid? eventId = null)
    {
        DomainResult<SeasonFinalStandings> result;
        LeaderboardSnapshot? snapshotToExport = null;
        SeasonFinalStandings? standingsToExport = null;
        IReadOnlyList<IDomainEvent>? eventsToPublish = null;

        using (_writeLock.EnterScope())
        {
            result = _inner.CloseSeason(seasonId, closedAtUtc, eventId);
            if (result.IsSuccess)
            {
                CachedReadState updatedState = CaptureReadState(_inner);
                Volatile.Write(ref _readState, updatedState);
                snapshotToExport = updatedState.Top100Snapshot;
                standingsToExport = result.Value;
                eventsToPublish = DrainEventsIfSinkConfigured();
            }
        }

        // External side effects execute strictly after releasing _writeLock to guarantee deadlock freedom.
        if (standingsToExport is not null)
        {
            PublishExternalEvents(eventsToPublish);
            if (_analyticsExporter is not null)
            {
                _analyticsExporter.ExportLeaderboardSnapshot(snapshotToExport!);
                _analyticsExporter.ExportSeasonFinalStandings(standingsToExport);
            }
        }

        return result;
    }

    public SeasonFinalStandings? GetFinalStandings()
    {
        return Volatile.Read(ref _readState).FinalStandings;
    }

    public IReadOnlyList<IDomainEvent> DrainDomainEvents()
    {
        using (_writeLock.EnterScope())
        {
            return _inner.DrainDomainEvents();
        }
    }

    private DomainResult<LeaderboardRecalculatedEvent> ExecuteRatingMutation(
        Func<ISeasonLeaderboard, DomainResult<LeaderboardRecalculatedEvent>> mutation)
    {
        DomainResult<LeaderboardRecalculatedEvent> result;
        LeaderboardSnapshot? snapshotToExport = null;
        IReadOnlyList<IDomainEvent>? eventsToPublish = null;

        using (_writeLock.EnterScope())
        {
            result = mutation(_inner);
            if (result.IsSuccess)
            {
                CachedReadState updatedState = CaptureReadState(_inner);
                Volatile.Write(ref _readState, updatedState);
                snapshotToExport = updatedState.Top100Snapshot;
                eventsToPublish = DrainEventsIfSinkConfigured();
            }
        }

        // External side effects execute strictly after releasing _writeLock to guarantee deadlock freedom.
        if (snapshotToExport is not null)
        {
            PublishExternalEvents(eventsToPublish);
            _analyticsExporter?.ExportLeaderboardSnapshot(snapshotToExport);
        }

        return result;
    }

    private IReadOnlyList<IDomainEvent>? DrainEventsIfSinkConfigured()
    {
        return _eventSink is not null ? _inner.DrainDomainEvents() : null;
    }

    private void PublishExternalEvents(IReadOnlyList<IDomainEvent>? eventsToPublish)
    {
        if (eventsToPublish is null)
        {
            return;
        }

        for (int index = 0; index < eventsToPublish.Count; index++)
        {
            _eventSink!.Publish(eventsToPublish[index]);
        }
    }

    private static CachedReadState CaptureReadState(ISeasonLeaderboard inner)
    {
        LeaderboardSnapshot top100Snapshot = inner.GetTop100Snapshot();
        ImmutableArray<LeaderboardEntry> allEntries = inner.GetAllEntries();

        ImmutableDictionary<PlayerId, LeaderboardEntry>.Builder lookupBuilder =
            ImmutableDictionary.CreateBuilder<PlayerId, LeaderboardEntry>();
        for (int index = 0; index < allEntries.Length; index++)
        {
            LeaderboardEntry entry = allEntries[index];
            lookupBuilder[entry.PlayerId] = entry;
        }

        return new CachedReadState(
            top100Snapshot,
            allEntries,
            lookupBuilder.ToImmutable(),
            inner.GetFinalStandings());
    }

    private sealed class CachedReadState
    {
        internal CachedReadState(
            LeaderboardSnapshot top100Snapshot,
            ImmutableArray<LeaderboardEntry> allEntries,
            ImmutableDictionary<PlayerId, LeaderboardEntry> entriesByPlayer,
            SeasonFinalStandings? finalStandings)
        {
            Top100Snapshot = top100Snapshot;
            AllEntries = allEntries;
            EntriesByPlayer = entriesByPlayer;
            FinalStandings = finalStandings;
        }

        internal LeaderboardSnapshot Top100Snapshot { get; }

        internal ImmutableArray<LeaderboardEntry> AllEntries { get; }

        internal ImmutableDictionary<PlayerId, LeaderboardEntry> EntriesByPlayer { get; }

        internal SeasonFinalStandings? FinalStandings { get; }
    }
}
