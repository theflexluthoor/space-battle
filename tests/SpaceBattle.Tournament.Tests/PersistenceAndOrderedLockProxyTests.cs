using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Tournament.Persistence;
using SpaceBattle.Tournament.Profiles;

namespace SpaceBattle.Tournament.Tests;

public sealed class PersistenceAndOrderedLockProxyTests
{
    private static readonly DateTimeOffset BaseUtc = new(2026, 12, 17, 14, 0, 0, TimeSpan.Zero);

    [Fact]
    public void InMemoryPlayerProfileRepository_PerformsCrudCanonicalOrderingAndValidation()
    {
        InMemoryPlayerProfileRepository repository = new();
        PlayerId lower = PlayerId.Parse("00000000-0000-0000-0000-000000000001");
        PlayerId upper = PlayerId.Parse("00000000-0000-0000-0000-000000000002");

        Assert.Throws<ArgumentException>(() => repository.FindById(default));
        Assert.Throws<ArgumentNullException>(() => repository.Save(null!));
        Assert.Throws<ArgumentException>(() => repository.ExecuteAtomic(default, _ => 1));
        Assert.Throws<ArgumentNullException>(() => repository.ExecuteAtomic<int>(lower, null!));
        Assert.Throws<ArgumentException>(() => repository.ExecutePairAtomic(default, upper, _ => 1));
        Assert.Throws<ArgumentException>(() => repository.ExecutePairAtomic(lower, default, _ => 1));
        Assert.Throws<ArgumentException>(() => repository.ExecutePairAtomic(lower, lower, _ => 1));
        Assert.Throws<ArgumentNullException>(() => repository.ExecutePairAtomic<int>(lower, upper, null!));

        Assert.Null(repository.FindById(lower));

        PlayerProfile upperProfile = PlayerProfile.Create(upper, BaseUtc).Value;
        PlayerProfile lowerProfile = PlayerProfile.Create(lower, BaseUtc).Value;
        repository.Save(upperProfile);
        repository.Save(lowerProfile);

        Assert.Same(lowerProfile, repository.FindById(lower));
        Assert.Equal([lower, upper], repository.GetAll().Select(static p => p.PlayerId).ToArray());

        int singleResult = repository.ExecuteAtomic(lower, repo => repo.FindById(lower)!.CurrentRating.Value);
        Assert.Equal(1000, singleResult);

        int pairResult = repository.ExecutePairAtomic(
            upper,
            lower,
            repo => repo.FindById(lower)!.CurrentRating.Value + repo.FindById(upper)!.CurrentRating.Value);
        Assert.Equal(2000, pairResult);
    }

    [Fact]
    public void OrderedLockProfileRepositoryProxy_EnforcesCanonicalOrderingScopeIsolationAndGuards()
    {
        Assert.Throws<ArgumentNullException>(() => new OrderedLockProfileRepositoryProxy(null!));

        InMemoryPlayerProfileRepository inner = new();
        OrderedLockProfileRepositoryProxy proxy = new(inner);

        PlayerId p1 = PlayerId.Parse("00000000-0000-0000-0000-000000000001");
        PlayerId p2 = PlayerId.Parse("00000000-0000-0000-0000-000000000002");
        PlayerId p3 = PlayerId.Parse("00000000-0000-0000-0000-000000000003");

        Assert.Equal((p1, p2), OrderedLockProfileRepositoryProxy.ResolveCanonicalLockOrder(p1, p2));
        Assert.Equal((p1, p2), OrderedLockProfileRepositoryProxy.ResolveCanonicalLockOrder(p2, p1));
        Assert.Throws<ArgumentException>(() => OrderedLockProfileRepositoryProxy.ResolveCanonicalLockOrder(default, p2));
        Assert.Throws<ArgumentException>(() => OrderedLockProfileRepositoryProxy.ResolveCanonicalLockOrder(p1, default));
        Assert.Throws<ArgumentException>(() => OrderedLockProfileRepositoryProxy.ResolveCanonicalLockOrder(p1, p1));

        Assert.Throws<ArgumentException>(() => proxy.FindById(default));
        Assert.Throws<ArgumentNullException>(() => proxy.Save(null!));
        Assert.Throws<ArgumentException>(() => proxy.ExecuteAtomic(default, _ => 1));
        Assert.Throws<ArgumentNullException>(() => proxy.ExecuteAtomic<int>(p1, null!));
        Assert.Throws<ArgumentNullException>(() => proxy.ExecutePairAtomic<int>(p1, p2, null!));

        PlayerProfile profile1 = PlayerProfile.Create(p1, BaseUtc).Value;
        PlayerProfile profile2 = PlayerProfile.Create(p2, BaseUtc).Value;
        PlayerProfile profile3 = PlayerProfile.Create(p3, BaseUtc).Value;
        proxy.Save(profile2);
        proxy.Save(profile1);

        Assert.Same(profile1, proxy.FindById(p1));
        Assert.Equal([p1, p2], proxy.GetAll().Select(static p => p.PlayerId).ToArray());

        // Single-player scoped access enforces lock ownership and forbids nesting.
        proxy.ExecuteAtomic(p1, scoped =>
        {
            Assert.Same(profile1, scoped.FindById(p1));
            scoped.Save(profile1);
            Assert.Equal(2, scoped.GetAll().Count);

            Assert.Throws<ArgumentException>(() => scoped.FindById(default));
            Assert.Throws<ArgumentNullException>(() => scoped.Save(null!));
            Assert.Throws<InvalidOperationException>(() => scoped.FindById(p2));
            Assert.Throws<InvalidOperationException>(() => scoped.Save(profile2));
            Assert.Throws<InvalidOperationException>(() => scoped.ExecuteAtomic(p1, _ => 1));
            Assert.Throws<InvalidOperationException>(() => scoped.ExecutePairAtomic(p1, p2, _ => 1));
            return 0;
        });

        // Pair scoped access allows both locked players regardless of argument order, blocks unlocked third player.
        proxy.ExecutePairAtomic(p2, p1, scoped =>
        {
            Assert.Same(profile1, scoped.FindById(p1));
            Assert.Same(profile2, scoped.FindById(p2));
            scoped.Save(profile1);
            scoped.Save(profile2);

            Assert.Throws<InvalidOperationException>(() => scoped.FindById(p3));
            Assert.Throws<InvalidOperationException>(() => scoped.Save(profile3));
            return 0;
        });
    }

    [Fact]
    public async Task OrderedLockProfileRepositoryProxy_ConcurrentOppositeOrderPairsNeverDeadlock()
    {
        InMemoryPlayerProfileRepository inner = new();
        OrderedLockProfileRepositoryProxy proxy = new(inner);

        PlayerId playerA = PlayerId.Parse("00000000-0000-0000-0000-00000000000a");
        PlayerId playerB = PlayerId.Parse("00000000-0000-0000-0000-00000000000b");
        PlayerId playerC = PlayerId.Parse("00000000-0000-0000-0000-00000000000c");
        PlayerId playerD = PlayerId.Parse("00000000-0000-0000-0000-00000000000d");
        SeasonId seasonId = SeasonId.Create("2026-S1");

        proxy.Save(PlayerProfile.Create(playerA, BaseUtc).Value);
        proxy.Save(PlayerProfile.Create(playerB, BaseUtc).Value);
        proxy.Save(PlayerProfile.Create(playerC, BaseUtc).Value);
        proxy.Save(PlayerProfile.Create(playerD, BaseUtc).Value);

        const int iterationsPerWorker = 200;
        using Barrier startBarrier = new(4);

        Task abWorker = Task.Factory.StartNew(
            () =>
            {
                startBarrier.SignalAndWait();
                for (int i = 0; i < iterationsPerWorker; i++)
                {
                    proxy.ExecutePairAtomic(playerA, playerB, scoped =>
                    {
                        PlayerProfile a = scoped.FindById(playerA)!;
                        PlayerProfile b = scoped.FindById(playerB)!;
                        SessionId session = SessionId.New();
                        _ = a.ApplyRatedMatch(session, seasonId, playerB, PlayerMatchOutcome.Win, 1, 1.0, 20, BaseUtc.AddSeconds(i));
                        _ = b.ApplyRatedMatch(session, seasonId, playerA, PlayerMatchOutcome.Loss, -1, 1.0, 20, BaseUtc.AddSeconds(i));
                        _ = a.DrainDomainEvents();
                        _ = b.DrainDomainEvents();
                        scoped.Save(a);
                        scoped.Save(b);
                        return 0;
                    });
                }
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);

        Task baWorker = Task.Factory.StartNew(
            () =>
            {
                startBarrier.SignalAndWait();
                for (int i = 0; i < iterationsPerWorker; i++)
                {
                    proxy.ExecutePairAtomic(playerB, playerA, scoped =>
                    {
                        PlayerProfile b = scoped.FindById(playerB)!;
                        PlayerProfile a = scoped.FindById(playerA)!;
                        SessionId session = SessionId.New();
                        _ = b.ApplyRatedMatch(session, seasonId, playerA, PlayerMatchOutcome.Win, 1, 1.0, 20, BaseUtc.AddSeconds(i));
                        _ = a.ApplyRatedMatch(session, seasonId, playerB, PlayerMatchOutcome.Loss, -1, 1.0, 20, BaseUtc.AddSeconds(i));
                        _ = a.DrainDomainEvents();
                        _ = b.DrainDomainEvents();
                        scoped.Save(b);
                        scoped.Save(a);
                        return 0;
                    });
                }
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);

        Task cdWorker = Task.Factory.StartNew(
            () =>
            {
                startBarrier.SignalAndWait();
                for (int i = 0; i < iterationsPerWorker; i++)
                {
                    proxy.ExecutePairAtomic(playerC, playerD, scoped =>
                    {
                        PlayerProfile c = scoped.FindById(playerC)!;
                        PlayerProfile d = scoped.FindById(playerD)!;
                        SessionId session = SessionId.New();
                        _ = c.ApplyRatedMatch(session, seasonId, playerD, PlayerMatchOutcome.Draw, 0, 1.0, 20, BaseUtc.AddSeconds(i));
                        _ = d.ApplyRatedMatch(session, seasonId, playerC, PlayerMatchOutcome.Draw, 0, 1.0, 20, BaseUtc.AddSeconds(i));
                        _ = c.DrainDomainEvents();
                        _ = d.DrainDomainEvents();
                        scoped.Save(c);
                        scoped.Save(d);
                        return 0;
                    });
                }
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);

        Task readerWorker = Task.Factory.StartNew(
            () =>
            {
                startBarrier.SignalAndWait();
                for (int i = 0; i < iterationsPerWorker; i++)
                {
                    Assert.Equal(4, proxy.GetAll().Count);
                }
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);

        await Task.WhenAll(abWorker, baWorker, cdWorker, readerWorker).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(iterationsPerWorker * 2, proxy.FindById(playerA)!.MatchHistory.Count);
        Assert.Equal(iterationsPerWorker * 2, proxy.FindById(playerB)!.MatchHistory.Count);
        Assert.Equal(1000, proxy.FindById(playerA)!.CurrentRating.Value);
        Assert.Equal(1000, proxy.FindById(playerB)!.CurrentRating.Value);
        Assert.Equal(iterationsPerWorker, proxy.FindById(playerC)!.MatchHistory.Count);
    }

    [Fact]
    public void ProcessedSessionStoreAndActiveBattleChecker_ValidateAndTrackState()
    {
        InMemoryProcessedSessionStore store = new();
        SessionId s1 = SessionId.Parse("00000000-0000-0000-0000-000000000001");
        SessionId s2 = SessionId.Parse("00000000-0000-0000-0000-000000000002");

        Assert.Throws<ArgumentException>(() => store.HasProcessed(default));
        Assert.Throws<ArgumentException>(() => store.TryMarkProcessed(default, BaseUtc));
        Assert.Throws<ArgumentException>(() => store.TryMarkProcessed(s1, default));

        Assert.False(store.HasProcessed(s1));
        Assert.True(store.TryMarkProcessed(s2, BaseUtc));
        Assert.True(store.TryMarkProcessed(s1, BaseUtc));
        Assert.False(store.TryMarkProcessed(s1, BaseUtc.AddMinutes(1)));
        Assert.True(store.HasProcessed(s1));
        Assert.Equal([s1, s2], store.GetProcessedSessionIds());

        InMemoryActiveBattleChecker checker = new();
        PlayerId playerId = PlayerId.New();

        Assert.Throws<ArgumentException>(() => checker.HasActiveBattle(default));
        Assert.Throws<ArgumentException>(() => checker.MarkBattleStarted(default));
        Assert.Throws<ArgumentException>(() => checker.MarkBattleEnded(default));

        Assert.False(checker.HasActiveBattle(playerId));
        checker.MarkBattleEnded(playerId); // No-op when not active.
        checker.MarkBattleStarted(playerId);
        checker.MarkBattleStarted(playerId); // Concurrent second match.
        Assert.True(checker.HasActiveBattle(playerId));
        checker.MarkBattleEnded(playerId);
        Assert.True(checker.HasActiveBattle(playerId)); // Still active in second match!
        checker.MarkBattleEnded(playerId);
        Assert.False(checker.HasActiveBattle(playerId));
    }
}
