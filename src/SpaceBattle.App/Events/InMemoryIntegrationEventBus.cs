using System.Collections.Concurrent;

using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;
using SpaceBattle.Tournament.Leaderboard;
using SpaceBattle.Tournament.Persistence;
using SpaceBattle.Tournament.Profiles;
using SpaceBattle.Tournament.Services;

namespace SpaceBattle.App.Events;

/// <summary>
/// In-memory inter-context integration event bus connecting <c>SpaceBattle.BattleCore</c> (Context 3)
/// and <c>SpaceBattle.Tournament</c> (Context 5) strictly through <see cref="IIntegrationEvent"/> contracts.
/// </summary>
public sealed class InMemoryIntegrationEventBus : IIntegrationEventPublisher
{
    private readonly Lock _registrationLock = new();
    private readonly Dictionary<Type, List<SubscriptionEntry>> _handlers = [];
    private readonly ConcurrentQueue<IIntegrationEvent> _publishedEvents = new();
    private long _nextSubscriptionId;

    public IReadOnlyList<IIntegrationEvent> PublishedEvents => Array.AsReadOnly(_publishedEvents.ToArray());

    public IDisposable Subscribe<TEvent>(IIntegrationEventConsumer<TEvent> consumer)
        where TEvent : class, IIntegrationEvent
    {
        ArgumentNullException.ThrowIfNull(consumer);

        long id = Interlocked.Increment(ref _nextSubscriptionId);
        SubscriptionEntry entry = new(id, (evt, ct) => consumer.HandleAsync((TEvent)evt, ct));

        using (_registrationLock.EnterScope())
        {
            if (!_handlers.TryGetValue(typeof(TEvent), out List<SubscriptionEntry>? list))
            {
                list = [];
                _handlers[typeof(TEvent)] = list;
            }

            list.Add(entry);
        }

        return new UnsubscribeHandle(this, typeof(TEvent), id);
    }

    public async Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken = default)
        where TEvent : class, IIntegrationEvent
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        cancellationToken.ThrowIfCancellationRequested();

        _publishedEvents.Enqueue(integrationEvent);

        Func<IIntegrationEvent, CancellationToken, Task>[] snapshot;
        using (_registrationLock.EnterScope())
        {
            if (!_handlers.TryGetValue(typeof(TEvent), out List<SubscriptionEntry>? handlers) || handlers.Count == 0)
            {
                return;
            }

            snapshot = new Func<IIntegrationEvent, CancellationToken, Task>[handlers.Count];
            for (int index = 0; index < handlers.Count; index++)
            {
                snapshot[index] = handlers[index].Handler;
            }
        }

        for (int index = 0; index < snapshot.Length; index++)
        {
            await snapshot[index](integrationEvent, cancellationToken).ConfigureAwait(false);
        }
    }

    private void Unsubscribe(Type eventType, long subscriptionId)
    {
        using (_registrationLock.EnterScope())
        {
            if (!_handlers.TryGetValue(eventType, out List<SubscriptionEntry>? handlers))
            {
                return;
            }

            _ = handlers.RemoveAll(entry => entry.Id == subscriptionId);
            if (handlers.Count == 0)
            {
                _ = _handlers.Remove(eventType);
            }
        }
    }

    private readonly record struct SubscriptionEntry(long Id, Func<IIntegrationEvent, CancellationToken, Task> Handler);

    private sealed class UnsubscribeHandle : IDisposable
    {
        private readonly InMemoryIntegrationEventBus _bus;
        private readonly Type _eventType;
        private readonly long _subscriptionId;
        private int _disposed;

        internal UnsubscribeHandle(InMemoryIntegrationEventBus bus, Type eventType, long subscriptionId)
        {
            _bus = bus;
            _eventType = eventType;
            _subscriptionId = subscriptionId;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                _bus.Unsubscribe(_eventType, _subscriptionId);
            }
        }
    }
}

/// <summary>
/// Integration consumer adapter bridging rated match processing (<see cref="BattleSessionCompletedHandler"/>)
/// with the season leaderboard (<see cref="ISeasonLeaderboard"/>) inside the Composition Root.
/// Serializes post-match profile-to-leaderboard projection under a dedicated flat lock to eliminate TOCTOU stale overwrites.
/// </summary>
public sealed class TournamentRatingAndLeaderboardConsumer : IIntegrationEventConsumer<BattleSessionCompletedEvent>
{
    private readonly BattleSessionCompletedHandler _ratingHandler;
    private readonly IPlayerProfileRepository _profileRepository;
    private readonly ISeasonLeaderboard _leaderboard;
    private readonly IActiveBattleChecker? _activeBattleChecker;
    private readonly PlayerDeactivationService? _deactivationService;
    private readonly ILeaderboardEventSink? _leaderboardEventSink;
    private readonly Lock _projectionLock = new();
    private readonly ConcurrentQueue<BattleSessionProcessingReport> _reports = new();
    private int _skippedWrongSeasonCount;
    private int _skippedClosedSeasonCount;
    private int _completedPendingDeactivationsCount;

    public TournamentRatingAndLeaderboardConsumer(
        BattleSessionCompletedHandler ratingHandler,
        IPlayerProfileRepository profileRepository,
        ISeasonLeaderboard leaderboard,
        IActiveBattleChecker? activeBattleChecker = null,
        PlayerDeactivationService? deactivationService = null,
        ILeaderboardEventSink? leaderboardEventSink = null)
    {
        ArgumentNullException.ThrowIfNull(ratingHandler);
        ArgumentNullException.ThrowIfNull(profileRepository);
        ArgumentNullException.ThrowIfNull(leaderboard);

        _ratingHandler = ratingHandler;
        _profileRepository = profileRepository;
        _leaderboard = leaderboard;
        _activeBattleChecker = activeBattleChecker;
        _deactivationService = deactivationService;
        _leaderboardEventSink = leaderboardEventSink;
    }

    public IReadOnlyList<BattleSessionProcessingReport> Reports => Array.AsReadOnly(_reports.ToArray());

    public int SkippedWrongSeasonCount => Volatile.Read(ref _skippedWrongSeasonCount);

    public int SkippedClosedSeasonCount => Volatile.Read(ref _skippedClosedSeasonCount);

    public int CompletedPendingDeactivationsCount => Volatile.Read(ref _completedPendingDeactivationsCount);

    public Task HandleAsync(BattleSessionCompletedEvent integrationEvent, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        cancellationToken.ThrowIfCancellationRequested();

        if (integrationEvent.SeasonId != _leaderboard.SeasonId)
        {
            Interlocked.Increment(ref _skippedWrongSeasonCount);
            return Task.CompletedTask;
        }

        if (_leaderboard.Status == SeasonStatus.Closed)
        {
            Interlocked.Increment(ref _skippedClosedSeasonCount);
            return Task.CompletedTask;
        }

        BattleSessionProcessingReport report = _ratingHandler.Process(integrationEvent);
        _reports.Enqueue(report);

        if (report.Outcome == BattleSessionProcessingOutcome.Processed)
        {
            // Auto-complete any deferred Flow 5.3 deactivation once the participant has no remaining active battles.
            TryCompletePendingDeactivation(integrationEvent.FirstPlayerId);
            TryCompletePendingDeactivation(integrationEvent.SecondPlayerId);

            // Flat projection lock guarantees the last thread finishing a player's concurrent matches
            // always projects the latest committed profile rating into the leaderboard (no TOCTOU stale write).
            IReadOnlyList<IDomainEvent>? drainedEvents = null;
            using (_projectionLock.EnterScope())
            {
                SyncPlayerToLeaderboard(integrationEvent.FirstPlayerId, integrationEvent.OccurredAtUtc);
                SyncPlayerToLeaderboard(integrationEvent.SecondPlayerId, integrationEvent.OccurredAtUtc);
                if (_leaderboardEventSink is not null)
                {
                    drainedEvents = _leaderboard.DrainDomainEvents();
                }
            }

            if (drainedEvents is not null)
            {
                for (int index = 0; index < drainedEvents.Count; index++)
                {
                    _leaderboardEventSink!.Publish(drainedEvents[index]);
                }
            }
        }

        return Task.CompletedTask;
    }

    public DomainResult<SeasonFinalStandings> CloseSeasonAndPublishEvents(DateTimeOffset closedAtUtc)
    {
        DomainResult<SeasonFinalStandings> closeResult;
        IReadOnlyList<IDomainEvent>? drainedEvents = null;

        using (_projectionLock.EnterScope())
        {
            closeResult = _leaderboard.CloseSeason(_leaderboard.SeasonId, closedAtUtc);
            if (closeResult.IsSuccess && _leaderboardEventSink is not null)
            {
                drainedEvents = _leaderboard.DrainDomainEvents();
            }
        }

        if (drainedEvents is not null)
        {
            for (int index = 0; index < drainedEvents.Count; index++)
            {
                _leaderboardEventSink!.Publish(drainedEvents[index]);
            }
        }

        return closeResult;
    }

    private void TryCompletePendingDeactivation(PlayerId playerId)
    {
        if (_deactivationService is null || _activeBattleChecker is null || _activeBattleChecker.HasActiveBattle(playerId))
        {
            return;
        }

        bool isDeactivationRequested = _profileRepository.ExecuteAtomic(playerId, scopedRepo =>
        {
            PlayerProfile? profile = scopedRepo.FindById(playerId);
            return profile is not null && profile.Status == PlayerProfileStatus.DeactivationRequested;
        });

        if (!isDeactivationRequested)
        {
            return;
        }

        Contracts.Results.DomainResult<PlayerDeactivationReport> completed =
            _deactivationService.CompletePendingDeactivation(playerId);
        if (completed.IsSuccess)
        {
            Interlocked.Increment(ref _completedPendingDeactivationsCount);
        }
    }

    private void SyncPlayerToLeaderboard(PlayerId playerId, DateTimeOffset occurredAtUtc)
    {
        (bool found, bool isDeactivated, Rating currentRating) = _profileRepository.ExecuteAtomic(playerId, scopedRepo =>
        {
            PlayerProfile? profile = scopedRepo.FindById(playerId);
            return profile is null
                ? (false, false, default(Rating))
                : (true, profile.IsDeactivated, profile.CurrentRating);
        });

        if (!found)
        {
            return;
        }

        if (isDeactivated)
        {
            _ = _leaderboard.FreezeDeactivatedPlayer(playerId, currentRating, occurredAtUtc);
        }
        else
        {
            _ = _leaderboard.UpsertPlayerRating(playerId, currentRating, occurredAtUtc);
        }
    }
}
