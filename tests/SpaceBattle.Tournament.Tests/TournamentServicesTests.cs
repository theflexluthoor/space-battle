using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;
using SpaceBattle.Tournament.Persistence;
using SpaceBattle.Tournament.Profiles;
using SpaceBattle.Tournament.RatingSystem;
using SpaceBattle.Tournament.Services;

namespace SpaceBattle.Tournament.Tests;

public sealed class TournamentServicesTests
{
    private static readonly DateTimeOffset BaseUtc = new(2026, 12, 17, 16, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task BattleSessionCompletedHandler_ValidatesGuardsHandlesUnratedIdempotencyAndOutcomes()
    {
        InMemoryPlayerProfileRepository innerRepo = new();
        OrderedLockProfileRepositoryProxy repo = new(innerRepo);
        InMemoryProcessedSessionStore store = new();
        EloRatingCalculator calculator = new();
        SlidingWindowAntiWinTradingPolicy policy = new();
        FixedTimeProvider clock = new(BaseUtc);

        Assert.Throws<ArgumentNullException>(() => new BattleSessionCompletedHandler(null!, store, calculator, policy, clock));
        Assert.Throws<ArgumentNullException>(() => new BattleSessionCompletedHandler(repo, null!, calculator, policy, clock));
        Assert.Throws<ArgumentNullException>(() => new BattleSessionCompletedHandler(repo, store, null!, policy, clock));
        Assert.Throws<ArgumentNullException>(() => new BattleSessionCompletedHandler(repo, store, calculator, null!, clock));
        Assert.Throws<ArgumentNullException>(() => new BattleSessionCompletedHandler(repo, store, calculator, policy, null!));

        BattleSessionCompletedHandler handler = new(repo, store, calculator, policy, clock);
        Assert.Throws<ArgumentNullException>(() => handler.Process(null!));

        PlayerId playerA = PlayerId.New();
        PlayerId playerB = PlayerId.New();
        SeasonId seasonId = SeasonId.Create("2026-S1");

        // Cancellation honored on HandleAsync.
        BattleSessionCompletedEvent unratedEvent = BattleSessionCompletedEvent.CreateVictory(
            SessionId.New(),
            seasonId,
            playerA,
            playerB,
            playerA,
            isRated: false,
            totalTicks: 25,
            BaseUtc);
        using CancellationTokenSource cancelledCts = new();
        cancelledCts.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => handler.HandleAsync(unratedEvent, cancelledCts.Token));

        // Unrated match skipped without creating profiles or marking processed.
        BattleSessionProcessingReport unratedReport = handler.Process(unratedEvent);
        Assert.Equal(BattleSessionProcessingOutcome.SkippedUnrated, unratedReport.Outcome);
        Assert.Null(unratedReport.AntiWinTradingEvaluation);
        Assert.Empty(unratedReport.DomainEvents);
        Assert.Null(repo.FindById(playerA));
        Assert.False(store.HasProcessed(unratedEvent.SessionId));

        // Rated victory by first player auto-creates profiles and applies Elo.
        BattleSessionCompletedEvent match1 = BattleSessionCompletedEvent.CreateVictory(
            SessionId.New(),
            seasonId,
            playerA,
            playerB,
            playerA,
            isRated: true,
            totalTicks: 30,
            BaseUtc);
        BattleSessionProcessingReport report1 = handler.Process(match1);
        Assert.Equal(match1.SessionId, report1.SessionId);
        Assert.Equal(BattleSessionProcessingOutcome.Processed, report1.Outcome);
        Assert.Equal(1016, repo.FindById(playerA)!.CurrentRating.Value);
        Assert.Equal(984, repo.FindById(playerB)!.CurrentRating.Value);
        Assert.Equal(2, report1.DomainEvents.Count);
        Assert.Equal(PlayerMatchOutcome.Win, report1.FirstPlayerRatingUpdated!.Outcome);
        Assert.Equal(PlayerMatchOutcome.Loss, report1.SecondPlayerRatingUpdated!.Outcome);

        // Idempotent redelivery via HandleAsync and Process leaves ratings unchanged.
        await handler.HandleAsync(match1);
        BattleSessionProcessingReport duplicateReport = handler.Process(match1);
        Assert.Equal(BattleSessionProcessingOutcome.SkippedDuplicateSession, duplicateReport.Outcome);
        Assert.Equal(1016, repo.FindById(playerA)!.CurrentRating.Value);
        Assert.Equal(984, repo.FindById(playerB)!.CurrentRating.Value);

        // Victory by second player and Draw outcomes.
        BattleSessionCompletedEvent match2 = BattleSessionCompletedEvent.CreateVictory(
            SessionId.New(),
            seasonId,
            playerA,
            playerB,
            playerB,
            isRated: true,
            totalTicks: 30,
            BaseUtc.AddMinutes(1));
        BattleSessionProcessingReport report2 = handler.Process(match2);
        Assert.Equal(PlayerMatchOutcome.Loss, report2.FirstPlayerRatingUpdated!.Outcome);
        Assert.Equal(PlayerMatchOutcome.Win, report2.SecondPlayerRatingUpdated!.Outcome);

        BattleSessionCompletedEvent match3 = BattleSessionCompletedEvent.CreateDraw(
            SessionId.New(),
            seasonId,
            playerA,
            playerB,
            isRated: true,
            totalTicks: 30,
            BaseUtc.AddMinutes(2));
        BattleSessionProcessingReport report3 = handler.Process(match3);
        Assert.Equal(PlayerMatchOutcome.Draw, report3.FirstPlayerRatingUpdated!.Outcome);
        Assert.Equal(PlayerMatchOutcome.Draw, report3.SecondPlayerRatingUpdated!.Outcome);

        // Profile-level idempotency when processed-session store is cold (first profile hit and second profile hit).
        BattleSessionCompletedHandler coldStoreHandler = new(repo, new InMemoryProcessedSessionStore(), calculator, policy, clock);
        Assert.Equal(BattleSessionProcessingOutcome.SkippedDuplicateSession, coldStoreHandler.Process(match1).Outcome);

        PlayerId playerC = PlayerId.New();
        PlayerId playerD = PlayerId.New();
        PlayerProfile profileD = PlayerProfile.Create(playerD, BaseUtc).Value;
        SessionId preRecordedSession = SessionId.New();
        _ = profileD.ApplyRatedMatch(preRecordedSession, seasonId, playerC, PlayerMatchOutcome.Win, 16, 1.0, 20, BaseUtc);
        repo.Save(profileD);
        BattleSessionCompletedEvent secondProfileDupEvent = BattleSessionCompletedEvent.CreateVictory(
            preRecordedSession,
            seasonId,
            playerC,
            playerD,
            playerD,
            isRated: true,
            totalTicks: 20,
            BaseUtc);
        Assert.Equal(BattleSessionProcessingOutcome.SkippedDuplicateSession, coldStoreHandler.Process(secondProfileDupEvent).Outcome);

        // Race-condition simulation: fast-path HasProcessed returns false, TryMarkProcessed inside lock returns false.
        BattleSessionCompletedHandler racingStoreHandler = new(repo, new RacingDuplicateSessionStore(), calculator, policy, clock);
        BattleSessionCompletedEvent racingEvent = BattleSessionCompletedEvent.CreateDraw(
            SessionId.New(),
            seasonId,
            playerA,
            playerB,
            isRated: true,
            totalTicks: 20,
            BaseUtc.AddMinutes(3));
        Assert.Equal(BattleSessionProcessingOutcome.SkippedDuplicateSession, racingStoreHandler.Process(racingEvent).Outcome);
    }

    [Fact]
    public void BattleSessionCompletedHandler_RespectsAntiWinTradingFloorAndDeactivatedParticipants()
    {
        OrderedLockProfileRepositoryProxy repo = new(new InMemoryPlayerProfileRepository());
        InMemoryProcessedSessionStore store = new();
        EloRatingCalculator calculator = new();
        SlidingWindowAntiWinTradingPolicy policy = new();
        FixedTimeProvider clock = new(BaseUtc);
        BattleSessionCompletedHandler handler = new(repo, store, calculator, policy, clock);

        PlayerId p1 = PlayerId.New();
        PlayerId p2 = PlayerId.New();
        SeasonId seasonId = SeasonId.Create("2026-S1");

        // Short match ("throw" below 10 ticks) yields 0 rating delta via HS-10.
        BattleSessionCompletedEvent throwMatch = BattleSessionCompletedEvent.CreateVictory(
            SessionId.New(),
            seasonId,
            p1,
            p2,
            p1,
            isRated: true,
            totalTicks: 3,
            BaseUtc);
        BattleSessionProcessingReport throwReport = handler.Process(throwMatch);
        Assert.Equal(0.0, throwReport.AntiWinTradingEvaluation!.GainMultiplier);
        Assert.Equal(1000, repo.FindById(p1)!.CurrentRating.Value);
        Assert.Equal(1000, repo.FindById(p2)!.CurrentRating.Value);

        // Minimum floor R >= 100 on defeat.
        PlayerId lowPlayer = PlayerId.New();
        PlayerId highPlayer = PlayerId.New();
        repo.Save(PlayerProfile.Create(lowPlayer, BaseUtc, Rating.Create(100).Value).Value);
        repo.Save(PlayerProfile.Create(highPlayer, BaseUtc, Rating.Create(1000).Value).Value);
        BattleSessionCompletedEvent floorMatch = BattleSessionCompletedEvent.CreateVictory(
            SessionId.New(),
            seasonId,
            lowPlayer,
            highPlayer,
            highPlayer,
            isRated: true,
            totalTicks: 25,
            BaseUtc.AddMinutes(1));
        _ = handler.Process(floorMatch);
        Assert.Equal(100, repo.FindById(lowPlayer)!.CurrentRating.Value);

        // One deactivated player (first player deactivated -> active second player updated, first frozen).
        PlayerId frozenFirst = PlayerId.New();
        PlayerId activeSecond = PlayerId.New();
        PlayerProfile frozenFirstProfile = PlayerProfile.Create(frozenFirst, BaseUtc).Value;
        Assert.True(frozenFirstProfile.RequestDeactivation(hasActiveBattle: false, BaseUtc.AddMinutes(1)).IsSuccess);
        repo.Save(frozenFirstProfile);

        BattleSessionCompletedEvent firstFrozenEvent = BattleSessionCompletedEvent.CreateVictory(
            SessionId.New(),
            seasonId,
            frozenFirst,
            activeSecond,
            activeSecond,
            isRated: true,
            totalTicks: 25,
            BaseUtc.AddMinutes(2));
        BattleSessionProcessingReport firstFrozenReport = handler.Process(firstFrozenEvent);
        Assert.Equal(BattleSessionProcessingOutcome.Processed, firstFrozenReport.Outcome);
        Assert.Null(firstFrozenReport.FirstPlayerRatingUpdated);
        Assert.NotNull(firstFrozenReport.SecondPlayerRatingUpdated);
        Assert.Equal(1000, repo.FindById(frozenFirst)!.CurrentRating.Value);
        Assert.Equal(1016, repo.FindById(activeSecond)!.CurrentRating.Value);

        // Second player deactivated -> first updated, second frozen.
        PlayerId activeFirst = PlayerId.New();
        PlayerId frozenSecond = PlayerId.New();
        PlayerProfile frozenSecondProfile = PlayerProfile.Create(frozenSecond, BaseUtc).Value;
        Assert.True(frozenSecondProfile.RequestDeactivation(hasActiveBattle: false, BaseUtc.AddMinutes(1)).IsSuccess);
        repo.Save(frozenSecondProfile);

        BattleSessionCompletedEvent secondFrozenEvent = BattleSessionCompletedEvent.CreateVictory(
            SessionId.New(),
            seasonId,
            activeFirst,
            frozenSecond,
            activeFirst,
            isRated: true,
            totalTicks: 25,
            BaseUtc.AddMinutes(2));
        BattleSessionProcessingReport secondFrozenReport = handler.Process(secondFrozenEvent);
        Assert.NotNull(secondFrozenReport.FirstPlayerRatingUpdated);
        Assert.Null(secondFrozenReport.SecondPlayerRatingUpdated);
        Assert.Equal(1016, repo.FindById(activeFirst)!.CurrentRating.Value);
        Assert.Equal(1000, repo.FindById(frozenSecond)!.CurrentRating.Value);

        // Both players deactivated -> SkippedAllParticipantsDeactivated.
        BattleSessionCompletedEvent bothFrozenEvent = BattleSessionCompletedEvent.CreateVictory(
            SessionId.New(),
            seasonId,
            frozenFirst,
            frozenSecond,
            frozenFirst,
            isRated: true,
            totalTicks: 25,
            BaseUtc.AddMinutes(3));
        BattleSessionProcessingReport bothFrozenReport = handler.Process(bothFrozenEvent);
        Assert.Equal(BattleSessionProcessingOutcome.SkippedAllParticipantsDeactivated, bothFrozenReport.Outcome);
        Assert.Empty(bothFrozenReport.DomainEvents);
    }

    [Fact]
    public void PlayerDeactivationService_CoordinatesActiveBattleBoundaryAndFinalizesPendingDeactivation()
    {
        OrderedLockProfileRepositoryProxy repo = new(new InMemoryPlayerProfileRepository());
        InMemoryActiveBattleChecker activeBattles = new();
        FixedTimeProvider clock = new(BaseUtc);

        Assert.Throws<ArgumentNullException>(() => new PlayerDeactivationService(null!, activeBattles, clock));
        Assert.Throws<ArgumentNullException>(() => new PlayerDeactivationService(repo, null!, clock));
        Assert.Throws<ArgumentNullException>(() => new PlayerDeactivationService(repo, activeBattles, null!));

        PlayerDeactivationService service = new(repo, activeBattles, clock);
        PlayerId playerId = PlayerId.New();
        PlayerId opponentId = PlayerId.New();

        Assert.Equal("PlayerDeactivation.EmptyPlayerId", service.RequestDeactivation(default).Error!.Code);
        Assert.Equal("PlayerDeactivation.EmptyPlayerId", service.CompletePendingDeactivation(default).Error!.Code);
        Assert.Equal("PlayerProfile.NotFound", service.RequestDeactivation(playerId).Error!.Code);
        Assert.Equal("PlayerProfile.NotFound", service.CompletePendingDeactivation(playerId).Error!.Code);

        repo.Save(PlayerProfile.Create(playerId, BaseUtc).Value);

        // Active battle in progress -> stays DeactivationRequested.
        activeBattles.MarkBattleStarted(playerId);
        clock.Advance(TimeSpan.FromMinutes(1));
        DomainResult<PlayerDeactivationReport> pendingResult = service.RequestDeactivation(playerId);
        Assert.True(pendingResult.IsSuccess);
        Assert.Equal(playerId, pendingResult.Value.PlayerId);
        Assert.Equal(PlayerProfileStatus.DeactivationRequested, pendingResult.Value.Status);
        Assert.True(pendingResult.Value.HasActiveBattle);
        Assert.Null(pendingResult.Value.FrozenRating);
        Assert.Single(pendingResult.Value.DomainEvents);
        Assert.IsType<DeactivationRequestedEvent>(pendingResult.Value.DomainEvents[0]);

        // Retrying while active battle is still running fails cleanly.
        Assert.Equal("PlayerProfile.DeactivationAlreadyRequested", service.RequestDeactivation(playerId).Error!.Code);
        Assert.Equal("PlayerProfile.ActiveBattleInProgress", service.CompletePendingDeactivation(playerId).Error!.Code);

        // Active battle finishes via handler, updating rating before final deactivation.
        BattleSessionCompletedHandler handler = new(
            repo,
            new InMemoryProcessedSessionStore(),
            new EloRatingCalculator(),
            new SlidingWindowAntiWinTradingPolicy(),
            clock);
        _ = handler.Process(BattleSessionCompletedEvent.CreateVictory(
            SessionId.New(),
            SeasonId.Create("2026-S1"),
            playerId,
            opponentId,
            playerId,
            isRated: true,
            totalTicks: 25,
            clock.GetUtcNow()));
        Assert.Equal(1016, repo.FindById(playerId)!.CurrentRating.Value);

        // Battle ends -> finalize pending deactivation and freeze rating at 1016.
        activeBattles.MarkBattleEnded(playerId);
        clock.Advance(TimeSpan.FromMinutes(2));
        DomainResult<PlayerDeactivationReport> finalized = service.CompletePendingDeactivation(playerId);
        Assert.True(finalized.IsSuccess);
        Assert.Equal(PlayerProfileStatus.Deactivated, finalized.Value.Status);
        Assert.False(finalized.Value.HasActiveBattle);
        Assert.Equal(1016, finalized.Value.FrozenRating!.Value.Value);
        Assert.Single(finalized.Value.DomainEvents);
        Assert.IsType<PlayerProfileDeactivatedEvent>(finalized.Value.DomainEvents[0]);

        // Direct deactivation when no active battle is present.
        PlayerId idlePlayer = PlayerId.New();
        repo.Save(PlayerProfile.Create(idlePlayer, BaseUtc).Value);
        DomainResult<PlayerDeactivationReport> immediate = service.RequestDeactivation(idlePlayer);
        Assert.True(immediate.IsSuccess);
        Assert.Equal(PlayerProfileStatus.Deactivated, immediate.Value.Status);
        Assert.Equal(Rating.DefaultInitial, immediate.Value.FrozenRating);
        Assert.Equal(2, immediate.Value.DomainEvents.Count);
    }

    [Fact]
    public async Task BattleSessionCompletedHandler_ConcurrentOppositeFinishesAndDuplicatesCompleteWithoutDeadlock()
    {
        OrderedLockProfileRepositoryProxy repo = new(new InMemoryPlayerProfileRepository());
        InMemoryProcessedSessionStore store = new();
        EloRatingCalculator calculator = new();
        AntiWinTradingConfig stressConfig = AntiWinTradingConfig.Create(
            TimeSpan.FromHours(1),
            maxFullRewardMatchesInWindow: 1000,
            maxRewardedMatchesInWindow: 2000,
            decayFactorPerExcessMatch: 0.5,
            minimumCredibleTicks: 5,
            shortMatchMultiplier: 0.0).Value;
        SlidingWindowAntiWinTradingPolicy policy = new(stressConfig);
        FixedTimeProvider clock = new(BaseUtc);
        BattleSessionCompletedHandler handler = new(repo, store, calculator, policy, clock);

        PlayerId playerA = PlayerId.Parse("00000000-0000-0000-0000-000000000010");
        PlayerId playerB = PlayerId.Parse("00000000-0000-0000-0000-000000000020");
        SeasonId seasonId = SeasonId.Create("2026-S1");

        const int matchesPerDirection = 100;
        BattleSessionCompletedEvent[] abEvents = Enumerable.Range(0, matchesPerDirection)
            .Select(i => BattleSessionCompletedEvent.CreateVictory(
                SessionId.New(),
                seasonId,
                playerA,
                playerB,
                playerA,
                isRated: true,
                totalTicks: 20,
                BaseUtc.AddSeconds(i)))
            .ToArray();

        BattleSessionCompletedEvent[] baEvents = Enumerable.Range(0, matchesPerDirection)
            .Select(i => BattleSessionCompletedEvent.CreateVictory(
                SessionId.New(),
                seasonId,
                playerB,
                playerA,
                playerB,
                isRated: true,
                totalTicks: 20,
                BaseUtc.AddSeconds(i)))
            .ToArray();

        // Deliver every match twice concurrently from opposite directions (tests both AB-BA lock order and idempotency).
        using Barrier startBarrier = new(4);
        Task t1 = Task.Factory.StartNew(
            () =>
            {
                startBarrier.SignalAndWait();
                foreach (BattleSessionCompletedEvent e in abEvents)
                {
                    _ = handler.Process(e);
                }
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
        Task t2 = Task.Factory.StartNew(
            () =>
            {
                startBarrier.SignalAndWait();
                foreach (BattleSessionCompletedEvent e in baEvents)
                {
                    _ = handler.Process(e);
                }
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
        Task t3 = Task.Factory.StartNew(
            () =>
            {
                startBarrier.SignalAndWait();
                foreach (BattleSessionCompletedEvent e in abEvents)
                {
                    _ = handler.Process(e);
                }
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
        Task t4 = Task.Factory.StartNew(
            () =>
            {
                startBarrier.SignalAndWait();
                foreach (BattleSessionCompletedEvent e in baEvents)
                {
                    _ = handler.Process(e);
                }
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);

        await Task.WhenAll(t1, t2, t3, t4).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(matchesPerDirection * 2, store.GetProcessedSessionIds().Count);
        Assert.Equal(matchesPerDirection * 2, repo.FindById(playerA)!.MatchHistory.Count);
        Assert.Equal(matchesPerDirection * 2, repo.FindById(playerB)!.MatchHistory.Count);
    }

    private sealed class RacingDuplicateSessionStore : IProcessedSessionStore
    {
        public bool HasProcessed(SessionId sessionId)
        {
            return false;
        }

        public bool TryMarkProcessed(SessionId sessionId, DateTimeOffset processedAtUtc)
        {
            return false;
        }

        public IReadOnlyList<SessionId> GetProcessedSessionIds()
        {
            return Array.AsReadOnly(Array.Empty<SessionId>());
        }
    }
}
