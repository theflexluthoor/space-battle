using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;
using SpaceBattle.Tournament.Analytics;
using SpaceBattle.Tournament.Leaderboard;
using SpaceBattle.Tournament.Persistence;
using SpaceBattle.Tournament.Profiles;
using SpaceBattle.Tournament.RatingSystem;
using SpaceBattle.Tournament.Services;

namespace SpaceBattle.Tournament.Tests;

public sealed class DeadlockFreeLeaderboardProxyTests
{
    private static readonly DateTimeOffset BaseUtc = new(2026, 12, 17, 19, 0, 0, TimeSpan.Zero);

    private static readonly JsonSerializerOptions IgnoreDefaultJsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
    };

    [Fact]
    public void ProxyAndExternalPorts_HandleReadsWritesFailuresAnalyticsAndManualDraining()
    {
        Assert.Throws<ArgumentNullException>(() => new DeadlockFreeLeaderboardProxy(null!));

        InMemoryAnalyticsExporter exporter = new();
        InMemoryLeaderboardEventSink sink = new();
        Assert.Throws<ArgumentNullException>(() => exporter.ExportLeaderboardSnapshot(null!));
        Assert.Throws<ArgumentNullException>(() => exporter.ExportSeasonFinalStandings(null!));
        Assert.Throws<ArgumentNullException>(() => sink.Publish(null!));

        SeasonId seasonId = SeasonId.Create("2026-S1");
        PlayerId p1 = PlayerId.Parse("00000000-0000-0000-0000-000000000001");
        PlayerId p2 = PlayerId.Parse("00000000-0000-0000-0000-000000000002");

        // Pre-populated inner leaderboard is captured immediately in proxy read snapshot.
        SeasonLeaderboard innerWithPorts = SeasonLeaderboard.Create(seasonId, BaseUtc).Value;
        Assert.True(innerWithPorts.UpsertPlayerRating(p1, Rating.Create(1100).Value, BaseUtc).IsSuccess);
        _ = innerWithPorts.DrainDomainEvents();

        DeadlockFreeLeaderboardProxy proxy = new(innerWithPorts, exporter);
        Assert.Equal(seasonId, proxy.SeasonId);
        Assert.Equal(SeasonStatus.Open, proxy.Status);
        Assert.Equal(1, proxy.Version);
        Assert.Null(proxy.GetFinalStandings());
        Assert.Equal(1100, proxy.FindPlayerEntry(p1)!.Rating.Value);
        Assert.Null(proxy.FindPlayerEntry(p2));
        Assert.Throws<ArgumentException>(() => proxy.FindPlayerEntry(default));
        Assert.Throws<ArgumentOutOfRangeException>(() => proxy.GetTop(0));

        // Successful upsert exports snapshot post-lock AND preserves DrainDomainEvents() ownership (strict LSP).
        Assert.True(proxy.UpsertPlayerRating(p2, Rating.Create(1250).Value, BaseUtc.AddMinutes(1)).IsSuccess);
        Assert.Equal(2, proxy.Version);
        Assert.Single(exporter.ExportedSnapshots);
        IReadOnlyList<IDomainEvent> upsertEvents = proxy.DrainDomainEvents();
        Assert.Single(upsertEvents);
        Assert.Empty(proxy.DrainDomainEvents());
        sink.Publish(upsertEvents[0]);
        Assert.Single(sink.PublishedEvents);
        Assert.Equal(p2, proxy.GetTop(1).Single().PlayerId);
        Assert.Equal(2, proxy.GetTop(10).Length);
        Assert.Equal(2, proxy.GetAllEntries().Length);

        // Freeze deactivated player succeeds, subsequent invalid mutation fails without calling external ports or emitting events.
        Assert.True(proxy.FreezeDeactivatedPlayer(p1, Rating.Create(1100).Value, BaseUtc.AddMinutes(2)).IsSuccess);
        Assert.Equal(2, exporter.ExportedSnapshots.Count);
        IReadOnlyList<IDomainEvent> freezeEvents = proxy.DrainDomainEvents();
        Assert.Single(freezeEvents);
        sink.Publish(freezeEvents[0]);
        Assert.Equal(2, sink.PublishedEvents.Count);

        Assert.True(proxy.UpsertPlayerRating(p1, Rating.Create(1300).Value, BaseUtc.AddMinutes(3)).IsFailure);
        Assert.Equal(2, exporter.ExportedSnapshots.Count);
        Assert.Empty(proxy.DrainDomainEvents());
        Assert.Equal(2, sink.PublishedEvents.Count);

        // Failed CloseSeason (wrong SeasonId) does not export or emit events.
        Assert.True(proxy.CloseSeason(SeasonId.Create("2026-S9"), BaseUtc.AddMinutes(4)).IsFailure);
        Assert.Empty(exporter.ExportedFinalStandings);
        Assert.Empty(proxy.DrainDomainEvents());

        // Valid CloseSeason exports both final snapshot and SeasonFinalStandings while leaving SeasonClosedEvent for caller drain.
        DomainResult<SeasonFinalStandings> closed = proxy.CloseSeason(seasonId, BaseUtc.AddMinutes(5));
        Assert.True(closed.IsSuccess);
        Assert.Equal(SeasonStatus.Closed, proxy.Status);
        Assert.Same(closed.Value, proxy.GetFinalStandings());
        Assert.Equal(3, exporter.ExportedSnapshots.Count);
        Assert.Single(exporter.ExportedFinalStandings);
        IReadOnlyList<IDomainEvent> closedEvents = proxy.DrainDomainEvents();
        Assert.Single(closedEvents);
        Assert.IsType<SeasonClosedEvent>(closedEvents[0]);
        sink.Publish(closedEvents[0]);
        Assert.Equal(3, sink.PublishedEvents.Count);
        Assert.IsType<SeasonClosedEvent>(sink.PublishedEvents[2]);

        // Proxy without analyticsExporter behaves identically for manual DrainDomainEvents().
        SeasonLeaderboard innerNoPorts = SeasonLeaderboard.Create(SeasonId.Create("2026-S2"), BaseUtc).Value;
        DeadlockFreeLeaderboardProxy bareProxy = new(innerNoPorts);
        Assert.True(bareProxy.UpsertPlayerRating(p1, Rating.Create(1150).Value, BaseUtc.AddMinutes(1)).IsSuccess);
        Assert.True(bareProxy.CloseSeason(SeasonId.Create("2026-S2"), BaseUtc.AddMinutes(2)).IsSuccess);
        Assert.Equal(2, bareProxy.DrainDomainEvents().Count);
        Assert.Empty(bareProxy.DrainDomainEvents());
    }

    [Fact]
    public void SeasonLeaderboard_And_DeadlockFreeLeaderboardProxy_ShouldSatisfyIdenticalLspContract()
    {
        SeasonId seasonId = SeasonId.Create("2026-LSP");
        PlayerId p1 = PlayerId.Parse("00000000-0000-0000-0000-000000000011");
        PlayerId p2 = PlayerId.Parse("00000000-0000-0000-0000-000000000012");
        Guid ev1 = Guid.Parse("11111111-1111-1111-1111-111111111111");
        Guid ev2 = Guid.Parse("22222222-2222-2222-2222-222222222222");
        Guid ev3 = Guid.Parse("33333333-3333-3333-3333-333333333333");
        Guid ev4 = Guid.Parse("44444444-4444-4444-4444-444444444444");

        InMemoryAnalyticsExporter exporter = new();
        ISeasonLeaderboard[] implementations =
        [
            SeasonLeaderboard.Create(seasonId, BaseUtc).Value,
            new DeadlockFreeLeaderboardProxy(SeasonLeaderboard.Create(seasonId, BaseUtc).Value, exporter),
        ];

        List<(long Version, SeasonStatus Status, IReadOnlyList<IDomainEvent> Events1, IReadOnlyList<IDomainEvent> Events2, IReadOnlyList<IDomainEvent> Events3, IReadOnlyList<IDomainEvent> Events4)> observed = [];

        foreach (ISeasonLeaderboard leaderboard in implementations)
        {
            Assert.True(leaderboard.UpsertPlayerRating(p1, Rating.Create(1100).Value, BaseUtc.AddMinutes(1), ev1).IsSuccess);
            Assert.True(leaderboard.UpsertPlayerRating(p2, Rating.Create(1200).Value, BaseUtc.AddMinutes(2), ev2).IsSuccess);
            IReadOnlyList<IDomainEvent> afterUpserts = leaderboard.DrainDomainEvents();
            IReadOnlyList<IDomainEvent> afterSecondDrain = leaderboard.DrainDomainEvents();

            Assert.True(leaderboard.FreezeDeactivatedPlayer(p1, Rating.Create(1100).Value, BaseUtc.AddMinutes(3), ev3).IsSuccess);
            IReadOnlyList<IDomainEvent> afterFreeze = leaderboard.DrainDomainEvents();

            Assert.True(leaderboard.CloseSeason(seasonId, BaseUtc.AddMinutes(4), ev4).IsSuccess);
            IReadOnlyList<IDomainEvent> afterClose = leaderboard.DrainDomainEvents();

            observed.Add((leaderboard.Version, leaderboard.Status, afterUpserts, afterSecondDrain, afterFreeze, afterClose));
        }

        Assert.Equal(observed[0].Version, observed[1].Version);
        Assert.Equal(observed[0].Status, observed[1].Status);
        Assert.Equal(observed[0].Events1, observed[1].Events1);
        Assert.Empty(observed[0].Events2);
        Assert.Empty(observed[1].Events2);
        Assert.Equal(observed[0].Events3, observed[1].Events3);
        Assert.Equal(observed[0].Events4, observed[1].Events4);
        Assert.Equal(4, exporter.ExportedSnapshots.Count);
        Assert.Single(exporter.ExportedFinalStandings);
    }

    [Fact]
    public void DeadlockFreeLeaderboardProxy_ReentrantExternalCallbacksDoNotDeadlock()
    {
        SeasonId seasonId = SeasonId.Create("2026-S1");
        SeasonLeaderboard inner = SeasonLeaderboard.Create(seasonId, BaseUtc).Value;
        PlayerId primaryPlayer = PlayerId.New();
        PlayerId callbackPlayer = PlayerId.New();

        ReentrantAnalyticsAndSink callback = new(callbackPlayer, BaseUtc.AddSeconds(30));
        DeadlockFreeLeaderboardProxy proxy = new(inner, callback);
        callback.AttachProxy(proxy);

        // Inside ExportLeaderboardSnapshot (post-lock in proxy) and Publish (post-lock via caller drain),
        // callback synchronously re-enters proxy (reads + writes) without deadlocking.
        DomainResult<LeaderboardRecalculatedEvent> result = proxy.UpsertPlayerRating(
            primaryPlayer,
            Rating.Create(1200).Value,
            BaseUtc);
        Assert.True(result.IsSuccess);
        IReadOnlyList<IDomainEvent> drained = proxy.DrainDomainEvents();
        Assert.Equal(2, drained.Count);
        for (int index = 0; index < drained.Count; index++)
        {
            callback.Publish(drained[index]);
        }

        Assert.True(callback.ObservedReadSnapshot);
        Assert.True(callback.ReentrantWriteSucceeded);
        Assert.Equal(2, proxy.GetAllEntries().Length);
    }

    [Fact]
    public void DeadlockFreeLeaderboardProxy_IntegratesEndToEndWithRatedBattlesAndJsonClosureSnapshot()
    {
        SeasonId seasonId = SeasonId.Create("2026-S1");
        OrderedLockProfileRepositoryProxy profileRepo = new(new InMemoryPlayerProfileRepository());
        InMemoryProcessedSessionStore processedStore = new();
        FixedTimeProvider clock = new(BaseUtc);
        BattleSessionCompletedHandler handler = new(
            profileRepo,
            processedStore,
            new EloRatingCalculator(),
            new SlidingWindowAntiWinTradingPolicy(),
            clock);
        InMemoryActiveBattleChecker activeBattles = new();
        PlayerDeactivationService deactivationService = new(profileRepo, activeBattles, clock);

        InMemoryAnalyticsExporter analytics = new();
        DeadlockFreeLeaderboardProxy leaderboard = new(
            SeasonLeaderboard.Create(seasonId, BaseUtc).Value,
            analytics);

        PlayerId alice = PlayerId.New();
        PlayerId bob = PlayerId.New();
        BattleSessionProcessingReport matchReport = handler.Process(BattleSessionCompletedEvent.CreateVictory(
            SessionId.New(),
            seasonId,
            alice,
            bob,
            alice,
            isRated: true,
            totalTicks: 40,
            BaseUtc.AddMinutes(1)));

        Assert.True(leaderboard.UpsertPlayerRating(
            matchReport.FirstPlayerRatingUpdated!.PlayerId,
            matchReport.FirstPlayerRatingUpdated.NewRating,
            matchReport.FirstPlayerRatingUpdated.OccurredAtUtc).IsSuccess);
        Assert.True(leaderboard.UpsertPlayerRating(
            matchReport.SecondPlayerRatingUpdated!.PlayerId,
            matchReport.SecondPlayerRatingUpdated.NewRating,
            matchReport.SecondPlayerRatingUpdated.OccurredAtUtc).IsSuccess);

        clock.Advance(TimeSpan.FromMinutes(2));
        DomainResult<PlayerDeactivationReport> deactivatedBob = deactivationService.RequestDeactivation(bob);
        Assert.True(deactivatedBob.IsSuccess);
        Assert.True(leaderboard.FreezeDeactivatedPlayer(bob, deactivatedBob.Value.FrozenRating!.Value, clock.GetUtcNow()).IsSuccess);

        clock.Advance(TimeSpan.FromMinutes(5));
        DomainResult<SeasonFinalStandings> finalStandings = leaderboard.CloseSeason(seasonId, clock.GetUtcNow());
        Assert.True(finalStandings.IsSuccess);
        Assert.Equal(1, finalStandings.Value.DeactivatedPlayersCount);
        Assert.Equal(alice, finalStandings.Value.Standings[0].PlayerId);

        string exportedJson = JsonSerializer.Serialize(analytics.ExportedFinalStandings[0], IgnoreDefaultJsonOptions);
        SeasonFinalStandings deserialized = JsonSerializer.Deserialize<SeasonFinalStandings>(exportedJson, IgnoreDefaultJsonOptions)!;
        Assert.Equal<LeaderboardEntry>(finalStandings.Value.Standings, deserialized.Standings);
    }

    [Fact]
    public async Task DeadlockFreeLeaderboardProxy_ConcurrentMassFinishReadersAndClosureNeverDeadlockOrLoseUpdates()
    {
        SeasonId seasonId = SeasonId.Create("2026-S1");
        InMemoryAnalyticsExporter analytics = new();
        InMemoryLeaderboardEventSink eventSink = new();
        DeadlockFreeLeaderboardProxy proxy = new(
            SeasonLeaderboard.Create(seasonId, BaseUtc).Value,
            analytics);

        const int writerCount = 6;
        const int readerCount = 4;
        const int playersPerWriter = 20;
        const int updatesPerPlayer = 5;

        PlayerId[][] writerPlayers = Enumerable.Range(0, writerCount)
            .Select(_ => Enumerable.Range(0, playersPerWriter).Select(_ => PlayerId.New()).ToArray())
            .ToArray();

        using Barrier startBarrier = new(writerCount + readerCount);
        using CancellationTokenSource stopReaders = new();

        Task[] writerTasks = Enumerable.Range(0, writerCount).Select(writerIndex => Task.Factory.StartNew(
            () =>
            {
                startBarrier.SignalAndWait();
                PlayerId[] players = writerPlayers[writerIndex];
                for (int round = 0; round < updatesPerPlayer; round++)
                {
                    for (int i = 0; i < players.Length; i++)
                    {
                        Rating rating = Rating.Create(1000 + (writerIndex * 50) + (round * 15) + i).Value;
                        DomainResult<LeaderboardRecalculatedEvent> update = proxy.UpsertPlayerRating(
                            players[i],
                            rating,
                            BaseUtc.AddSeconds((round * 100) + i));
                        Assert.True(update.IsSuccess);
                    }
                }
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default)).ToArray();

        Task[] readerTasks = Enumerable.Range(0, readerCount).Select(_ => Task.Factory.StartNew(
            () =>
            {
                startBarrier.SignalAndWait();
                while (!stopReaders.IsCancellationRequested)
                {
                    LeaderboardSnapshot snapshot = proxy.GetTop100Snapshot();
                    Assert.True(snapshot.Entries.Length <= ISeasonLeaderboard.TopLeaderboardLimit);
                    for (int i = 1; i < snapshot.Entries.Length; i++)
                    {
                        LeaderboardEntry prev = snapshot.Entries[i - 1];
                        LeaderboardEntry curr = snapshot.Entries[i];
                        Assert.Equal(i + 1, curr.Rank);
                        Assert.True(
                            prev.Rating.Value > curr.Rating.Value
                            || (prev.Rating.Value == curr.Rating.Value && prev.PlayerId < curr.PlayerId));
                    }

                    ImmutableArray<LeaderboardEntry> top10 = proxy.GetTop(10);
                    Assert.True(top10.Length <= 10);
                }
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default)).ToArray();

        await Task.WhenAll(writerTasks).WaitAsync(TimeSpan.FromSeconds(10));
        await stopReaders.CancelAsync();
        await Task.WhenAll(readerTasks).WaitAsync(TimeSpan.FromSeconds(5));

        int expectedWrites = writerCount * playersPerWriter * updatesPerPlayer;
        int expectedPlayers = writerCount * playersPerWriter;
        Assert.Equal(expectedWrites, proxy.Version);
        Assert.Equal(expectedPlayers, proxy.GetAllEntries().Length);
        Assert.Equal(ISeasonLeaderboard.TopLeaderboardLimit, proxy.GetTop100Snapshot().Entries.Length);
        Assert.Equal(expectedWrites, analytics.ExportedSnapshots.Count);
        IReadOnlyList<IDomainEvent> drainedWriteEvents = proxy.DrainDomainEvents();
        for (int index = 0; index < drainedWriteEvents.Count; index++)
        {
            eventSink.Publish(drainedWriteEvents[index]);
        }

        Assert.Equal(expectedWrites, eventSink.PublishedEvents.Count);

        // Concurrent season closure race: exactly 1 caller succeeds, all others see AlreadyClosed.
        using Barrier closeBarrier = new(4);
        Task<DomainResult<SeasonFinalStandings>>[] closeTasks = Enumerable.Range(0, 4)
            .Select(_ => Task.Factory.StartNew(
                () =>
                {
                    closeBarrier.SignalAndWait();
                    return proxy.CloseSeason(seasonId, BaseUtc.AddHours(1));
                },
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default))
            .ToArray();

        DomainResult<SeasonFinalStandings>[] closeResults = await Task.WhenAll(closeTasks).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Single(closeResults, static r => r.IsSuccess);
        Assert.Equal(3, closeResults.Count(static r => r.IsFailure && r.Error.Code == "SeasonLeaderboard.AlreadyClosed"));

        long finalVersion = proxy.Version;
        Assert.Equal(expectedWrites + 1, finalVersion);
        Assert.Equal(SeasonStatus.Closed, proxy.Status);
        Assert.Single(analytics.ExportedFinalStandings);

        // Post-closure mutations are strictly rejected and final standings remain immutable.
        Assert.Equal(
            "SeasonLeaderboard.SeasonClosed",
            proxy.UpsertPlayerRating(writerPlayers[0][0], Rating.Create(2500).Value, BaseUtc.AddHours(2)).Error!.Code);
        Assert.Equal(finalVersion, proxy.Version);
        Assert.Equal(expectedPlayers, proxy.GetFinalStandings()!.TotalPlayers);
    }

    private sealed class ReentrantAnalyticsAndSink : IAnalyticsExporter, ILeaderboardEventSink
    {
        private readonly PlayerId _callbackPlayerId;
        private readonly DateTimeOffset _timestamp;
        private DeadlockFreeLeaderboardProxy? _proxy;
        private int _reentered;

        public ReentrantAnalyticsAndSink(PlayerId callbackPlayerId, DateTimeOffset timestamp)
        {
            _callbackPlayerId = callbackPlayerId;
            _timestamp = timestamp;
        }

        public bool ObservedReadSnapshot { get; private set; }

        public bool ReentrantWriteSucceeded { get; private set; }

        public void AttachProxy(DeadlockFreeLeaderboardProxy proxy)
        {
            _proxy = proxy;
        }

        public void ExportLeaderboardSnapshot(LeaderboardSnapshot snapshot)
        {
            ObservedReadSnapshot = _proxy!.GetTop100Snapshot().Version >= snapshot.Version;
            if (Interlocked.Exchange(ref _reentered, 1) == 0)
            {
                DomainResult<LeaderboardRecalculatedEvent> write = _proxy.UpsertPlayerRating(
                    _callbackPlayerId,
                    Rating.Create(1350).Value,
                    _timestamp);
                ReentrantWriteSucceeded = write.IsSuccess;
            }
        }

        public void ExportSeasonFinalStandings(SeasonFinalStandings finalStandings)
        {
        }

        public void Publish(IDomainEvent domainEvent)
        {
            _ = _proxy!.GetTop100Snapshot();
        }
    }
}
