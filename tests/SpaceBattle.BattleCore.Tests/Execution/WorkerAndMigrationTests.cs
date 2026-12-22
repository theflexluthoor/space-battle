using SpaceBattle.BattleCore.Abstractions;
using SpaceBattle.BattleCore.Catalogs;
using SpaceBattle.BattleCore.Commands;
using SpaceBattle.BattleCore.Execution;
using SpaceBattle.BattleCore.Session;
using SpaceBattle.BattleCore.Tests.EndToEnd;
using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Tests.Execution;

public sealed class WorkerAndMigrationTests
{
    private static readonly DateTimeOffset BaseUtc = new(2026, 12, 17, 21, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task BattleWorker_SupportsMoveToSoftStopHardStopRelayOverflowAndOrphanSweep()
    {
        FixedTimeProvider clock = new(BaseUtc);
        WorkerOptions tightOptions = WorkerOptions.Create(
            inputQueueCapacity: 2,
            maxInputBatchSize: 2,
            maxMessagesPerGameQuantum: 2,
            maxForwardingHops: 2,
            idleWaitTimeout: TimeSpan.FromMilliseconds(2),
            orphanIdleTimeout: TimeSpan.FromSeconds(5)).Value;

        Assert.Throws<ArgumentException>(() => new BattleWorker(" ", clock));
        Assert.Throws<ArgumentNullException>(() => new BattleWorker("w", null!));
        Assert.Throws<ArgumentNullException>(() => WorkerStates.CreateMoveTo(null!));

        using BattleWorker worker1 = new("worker-1", clock, tightOptions);
        using BattleWorker worker2 = new("worker-2", clock, tightOptions);

        Assert.NotEqual(worker1.ThreadId, worker2.ThreadId);
        Assert.Equal(WorkerStateKind.Running, worker1.StateKind);
        await Assert.ThrowsAsync<ArgumentNullException>(() => worker1.TransitionToMoveToAsync(null!));
        await Assert.ThrowsAsync<ArgumentException>(() => worker1.TransitionToMoveToAsync(worker1));
        await Assert.ThrowsAsync<ArgumentNullException>(() => worker1.EnqueueControlTask(null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => worker1.EnqueueControlQuery<int>(null!));
        await Assert.ThrowsAsync<ArgumentException>(() => worker1.SoftStopAsync(worker1));
        Assert.Throws<ArgumentNullException>(() => worker1.InstallMigrationProxy(null!));
        Assert.Throws<ArgumentNullException>(() => worker1.RequestStateTransition(null!));
        Assert.Throws<ArgumentNullException>(() => worker1.ForwardNonBlocking(null!, new ProbeSessionTask(SessionId.New(), 0)));
        Assert.Throws<ArgumentNullException>(() => worker1.ForwardNonBlocking(worker2, null!));

        // GameMigrationProxy validation & hop-limit / resolver coverage.
        SessionId probeSession = SessionId.New();
        Assert.Throws<ArgumentException>(() => new GameMigrationProxy(default, worker2, 1));
        Assert.Throws<ArgumentNullException>(() => new GameMigrationProxy(probeSession, null!, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new GameMigrationProxy(probeSession, worker2, 0));

        GameMigrationProxy proxyWithoutResolver = new(probeSession, worker2, generation: 1);
        Assert.Equal(1, proxyWithoutResolver.Generation);
        Assert.Throws<ArgumentNullException>(() => proxyWithoutResolver.TryForward(null!, worker1));
        Assert.Throws<ArgumentNullException>(() => proxyWithoutResolver.TryForward(new ProbeSessionTask(probeSession, 0), null!));

        // Transition worker1 -> MoveTo(worker2), let it experience one idle timeout, then verify batch redirection.
        await worker1.TransitionToMoveToAsync(worker2).WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(15);
        using ManualResetEventSlim releaseMoveBatch = new(false);
        using ManualResetEventSlim moveBatchHeld = new(false);
        Task holdMoveBatch = worker1.EnqueueControlTask(_ =>
        {
            moveBatchHeld.Set();
            releaseMoveBatch.Wait(TimeSpan.FromSeconds(5));
        });
        Assert.True(moveBatchHeld.Wait(TimeSpan.FromSeconds(5)));

        ProbeSessionTask redirectedTask1 = new(probeSession, hopCount: 0);
        ProbeSessionTask redirectedTask2 = new(probeSession, hopCount: 0);
        Assert.True(worker1.TaskWriter.TryEnqueue(redirectedTask1));
        Assert.True(worker1.TaskWriter.TryEnqueue(redirectedTask2));
        releaseMoveBatch.Set();
        await holdMoveBatch.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(worker2.ThreadId, await redirectedTask1.ExecutedThreadTask.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(worker2.ThreadId, await redirectedTask2.ExecutedThreadTask.WaitAsync(TimeSpan.FromSeconds(5)));

        ProbeSessionTask hopExceededInMoveTo = new(probeSession, hopCount: tightOptions.MaxForwardingHops);
        Assert.True(worker1.TaskWriter.TryEnqueue(hopExceededInMoveTo));
        string cancelReason = await hopExceededInMoveTo.CancelledReasonTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Contains("hop limit", cancelReason, StringComparison.OrdinalIgnoreCase);

        await worker1.TransitionToRunningAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(WorkerStateKind.Running, worker1.StateKind);
        Assert.True(worker1.ProcessedTaskCount > 0);

        // Pre-enqueue 3 messages onto a game on worker1 (MaxMessagesPerGameQuantum = 2) so ActiveGameCount > 0 across iterations.
        (BattleSession multiQuantumSession, Dictionary<FleetId, QueuedBotCommandSource> multiQuantumSources) =
            ExecutionPrimitivesAndSchedulerTests.CreateTestSession(SessionId.New(), maxTicks: 20);
        GameActor multiQuantumActor = new(multiQuantumSession, multiQuantumSources, BaseUtc);
        Assert.True(multiQuantumActor.MessageWriter.TryEnqueue(new AdvanceTickMessage(1)));
        Assert.True(multiQuantumActor.MessageWriter.TryEnqueue(new AdvanceTickMessage(1)));
        Assert.True(multiQuantumActor.MessageWriter.TryEnqueue(new AdvanceTickMessage(1)));
        BattleSessionExecutionProxy multiQuantumProxy = await BattleSessionExecutionProxy.AttachAsync(multiQuantumActor, worker1);
        await SpinWaitUntilAsync(async () => (await multiQuantumProxy.GetSnapshotAsync()).TickNumber >= 3, TimeSpan.FromSeconds(5));

        // Orphan eviction on live worker when clock advances past OrphanIdleTimeout.
        (BattleSession orphanSession, Dictionary<FleetId, QueuedBotCommandSource> orphanSources) =
            ExecutionPrimitivesAndSchedulerTests.CreateTestSession(SessionId.New());
        GameActor orphanActor = new(orphanSession, orphanSources, BaseUtc);
        BattleSessionExecutionProxy orphanProxy = await BattleSessionExecutionProxy.AttachAsync(orphanActor, worker1);

        clock.Advance(TimeSpan.FromSeconds(10));
        await worker1.EnqueueControlTask(static _ => { }).WaitAsync(TimeSpan.FromSeconds(5));
        await SpinWaitUntilAsync(() => worker1.EvictedOrphanCount >= 1, TimeSpan.FromSeconds(5));

        DomainResult<TickExecutionReport> afterOrphan = await orphanProxy.StepTickAsync();
        Assert.True(afterOrphan.IsFailure);
        Assert.Equal("Execution.SessionNotFound", afterOrphan.Error.Code);
        await Assert.ThrowsAsync<InvalidOperationException>(() => orphanProxy.GetSnapshotAsync());

        // ForwardNonBlocking relay buffer overflow (block worker2 temporarily so its queue fills, verify non-blocking relay flushes).
        using ManualResetEventSlim releaseWorker2 = new(false);
        using ManualResetEventSlim worker2Blocked = new(false);
        Task blocker = worker2.EnqueueControlTask(_ =>
        {
            worker2Blocked.Set();
            releaseWorker2.Wait(TimeSpan.FromSeconds(5));
        });
        Assert.True(worker2Blocked.Wait(TimeSpan.FromSeconds(5)));

        // Fill worker2's bounded queue (capacity=2) and force relay buffer on worker1.
        ProbeSessionTask t1 = new(SessionId.New(), 0);
        ProbeSessionTask t2 = new(SessionId.New(), 0);
        ProbeSessionTask t3 = new(SessionId.New(), 0);
        ProbeSessionTask t4 = new(SessionId.New(), 0);
        await worker1.EnqueueControlTask(context =>
        {
            context.SuspendGameScheduling();
            context.ResumeGameScheduling();
            context.ForwardNonBlocking(worker2, t1);
            context.ForwardNonBlocking(worker2, t2);
            context.ForwardNonBlocking(worker2, t3);
            context.ForwardNonBlocking(worker2, t4);
        }).WaitAsync(TimeSpan.FromSeconds(5));

        // Give worker1 a brief moment to exercise the blocked-relay yield path before releasing worker2.
        await Task.Delay(15);
        releaseWorker2.Set();
        await blocker.WaitAsync(TimeSpan.FromSeconds(5));
        int[] threads = await Task.WhenAll(
            t1.ExecutedThreadTask,
            t2.ExecutedThreadTask,
            t3.ExecutedThreadTask,
            t4.ExecutedThreadTask).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.All(threads, id => Assert.Equal(worker2.ThreadId, id));

        // GameMigrationProxy forwarding + hop limit + stopped target cancellation.
        await worker1.EnqueueControlTask(context =>
        {
            context.InstallMigrationProxy(proxyWithoutResolver);
            ProbeSessionTask validForward = new(probeSession, 0);
            Assert.True(proxyWithoutResolver.TryForward(validForward, context));

            ProbeSessionTask overHop = new(probeSession, tightOptions.MaxForwardingHops);
            Assert.False(proxyWithoutResolver.TryForward(overHop, context));
            Assert.True(overHop.CancelledReasonTask.IsCompleted);
            context.RemoveMigrationProxy(probeSession);
        }).WaitAsync(TimeSpan.FromSeconds(5));

        // HardStop cancels remaining queued tasks and relays immediately, and subsequent stops are idempotent.
        using BattleWorker hardStopWorker = new("hard-stop-worker", clock, tightOptions);
        using ManualResetEventSlim releaseHard = new(false);
        using ManualResetEventSlim hardBlocked = new(false);
        Task hardBlocker = hardStopWorker.EnqueueControlTask(_ =>
        {
            hardBlocked.Set();
            releaseHard.Wait(TimeSpan.FromSeconds(5));
        });
        Assert.True(hardBlocked.Wait(TimeSpan.FromSeconds(5)));

        ProbeSessionTask cancelledTask = new(SessionId.New(), 0);
        Assert.True(hardStopWorker.TaskWriter.TryEnqueue(cancelledTask));
        Task stopTask = hardStopWorker.HardStopAsync();
        releaseHard.Set();
        await Task.WhenAll(hardBlocker, stopTask).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(WorkerStateKind.Stopped, hardStopWorker.StateKind);
        await hardStopWorker.StoppedTask.WaitAsync(TimeSpan.FromSeconds(5));
        string hardCancelReason = await cancelledTask.CancelledReasonTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Contains("hard-stopped", hardCancelReason, StringComparison.OrdinalIgnoreCase);

        // Idempotent HardStop, SoftStop, Dispose, and rejection of control tasks on stopped worker.
        await hardStopWorker.HardStopAsync();
        await hardStopWorker.SoftStopAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => hardStopWorker.EnqueueControlTask(static _ => { }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => hardStopWorker.EnqueueControlQuery(static _ => 1));

        // Forwarding to stopped worker cancels task immediately.
        ProbeSessionTask toStopped = new(SessionId.New(), 0);
        await worker1.EnqueueControlTask(ctx => ctx.ForwardNonBlocking(hardStopWorker, toStopped)).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Contains("stopped", await toStopped.CancelledReasonTask.WaitAsync(TimeSpan.FromSeconds(5)), StringComparison.OrdinalIgnoreCase);

        await worker1.SoftStopAsync().WaitAsync(TimeSpan.FromSeconds(5));
        await worker2.SoftStopAsync().WaitAsync(TimeSpan.FromSeconds(5));
        worker1.Dispose();
        worker1.Dispose();
    }

    [Fact]
    public async Task LiveThreadMigration_ChangesManagedThreadIdAndPreserves100PercentBitExactDeterminism()
    {
        FixedTimeProvider clock = new(BaseUtc);
        SessionId sessionId = SessionId.Parse("22222222-2222-2222-2222-222222222222");
        ShipId ship1 = ShipId.Parse("cccccccc-0000-0000-0000-000000000001");
        ShipId ship2 = ShipId.Parse("cccccccc-0000-0000-0000-000000000002");
        WeaponTypeId torpedo = WeaponTypeId.Create("torpedo");

        // Deterministic scripted bots firing torpedoes and advancing.
        IBotCommandSource CreateBot1() => new ScriptedBotCommandSource(ctx =>
            ctx.TickNumber % 2 == 1
                ? [new LaunchMissileCommand(ship1, torpedo)]
                : [new MoveShipCommand(ship1)]);

        IBotCommandSource CreateBot2() => new ScriptedBotCommandSource(ctx =>
            ctx.TickNumber % 3 == 1
                ? [new LaunchMissileCommand(ship2, torpedo)]
                : [new MoveShipCommand(ship2)]);

        // 1. Reference single-threaded battle on the test thread.
        (BattleSession referenceSession, Dictionary<FleetId, QueuedBotCommandSource> refSources) =
            ExecutionPrimitivesAndSchedulerTests.CreateTestSession(
                sessionId,
                maxTicks: 25,
                seed: 777,
                firstFallback: CreateBot1(),
                secondFallback: CreateBot2());

        List<SectorRadarSnapshot> referenceHistory = [];
        FleetId fleet1 = referenceSession.Fleets[0].Id;
        while (referenceSession.Status == BattleSessionStatus.Running)
        {
            if (referenceSession.CurrentTick == 3)
            {
                Assert.True(refSources[fleet1].TryEnqueueCommand(new LaunchMissileCommand(ship1, torpedo)));
            }

            DomainResult<TickExecutionReport> tick = referenceSession.StepTick();
            Assert.True(tick.IsSuccess);
            referenceHistory.Add(tick.Value.RadarSnapshot);
        }

        // 2. Live multi-threaded battle migrating Worker-1 -> Worker-2 -> Worker-1 mid-combat!
        (BattleSession migratedSession, Dictionary<FleetId, QueuedBotCommandSource> migratedSources) =
            ExecutionPrimitivesAndSchedulerTests.CreateTestSession(
                sessionId,
                maxTicks: 25,
                seed: 777,
                firstFallback: CreateBot1(),
                secondFallback: CreateBot2());

        using BattleWorker worker1 = new("worker-1", clock);
        using BattleWorker worker2 = new("worker-2", clock);

        GameActor actor = new(migratedSession, migratedSources, BaseUtc);
        BattleSessionExecutionProxy proxy = await BattleSessionExecutionProxy.AttachAsync(actor, worker1);

        Assert.Equal(sessionId, proxy.SessionId);
        Assert.Equal("worker-1", proxy.CurrentWorkerId);
        Assert.Equal(worker1.ThreadId, proxy.LastExecutedThreadId);
        Assert.Equal(0, proxy.MigrationGeneration);

        // Validation guards on proxy.
        await Assert.ThrowsAsync<ArgumentException>(() => proxy.SubmitCommandAsync(default, new MoveShipCommand(ship1)));
        await Assert.ThrowsAsync<ArgumentNullException>(() => proxy.SubmitCommandAsync(fleet1, null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => proxy.MigrateToAsync(null!));

        DomainResult<BattleSessionMigratedEvent> sameWorker = await proxy.MigrateToAsync(worker1);
        Assert.True(sameWorker.IsFailure);
        Assert.Equal("Execution.AlreadyOnTargetWorker", sameWorker.Error.Code);

        List<SectorRadarSnapshot> migratedHistory = [];
        for (int step = 0; step < referenceHistory.Count; step++)
        {
            if (step == 2)
            {
                // Live migration Worker-1 -> Worker-2 mid-battle!
                DomainResult<BattleSessionMigratedEvent> migration1 = await proxy.MigrateToAsync(worker2);
                Assert.True(migration1.IsSuccess);
                Assert.Equal("worker-1", migration1.Value.FromWorkerId);
                Assert.Equal("worker-2", migration1.Value.ToWorkerId);
                Assert.Equal(worker1.ThreadId, migration1.Value.FromThreadId);
                Assert.Equal(worker2.ThreadId, migration1.Value.ToThreadId);
                Assert.NotEqual(migration1.Value.FromThreadId, migration1.Value.ToThreadId);
                Assert.Equal(2, migration1.Value.AtTick);
                Assert.Equal(1, migration1.Value.Generation);
                Assert.Equal("worker-2", proxy.CurrentWorkerId);
                Assert.Equal(1, proxy.MigrationGeneration);
            }

            if (step == 3)
            {
                DomainResult submit = await proxy.SubmitCommandAsync(fleet1, new LaunchMissileCommand(ship1, torpedo));
                Assert.True(submit.IsSuccess);
            }

            if (step == 4)
            {
                // Migrate back Worker-2 -> Worker-1!
                DomainResult<BattleSessionMigratedEvent> migration2 = await proxy.MigrateToAsync(worker1);
                Assert.True(migration2.IsSuccess);
                Assert.Equal(worker2.ThreadId, migration2.Value.FromThreadId);
                Assert.Equal(worker1.ThreadId, migration2.Value.ToThreadId);
                Assert.Equal(2, migration2.Value.Generation);
            }

            DomainResult<TickExecutionReport> tick = await proxy.StepTickAsync();
            Assert.True(tick.IsSuccess);
            migratedHistory.Add(tick.Value.RadarSnapshot);
        }

        // Verify 100% tick-by-tick determinism!
        SectorRadarSnapshot finalMigratedSnapshot = await proxy.GetSnapshotAsync();
        Assert.Equal(referenceHistory.Count, migratedHistory.Count);
        for (int i = 0; i < referenceHistory.Count; i++)
        {
            Assert.Equal(referenceHistory[i].TickNumber, migratedHistory[i].TickNumber);
            Assert.Equal(referenceHistory[i].Status, migratedHistory[i].Status);
            Assert.Equal(referenceHistory[i].Outcome, migratedHistory[i].Outcome);
            Assert.Equal(referenceHistory[i].Fleets.Count, migratedHistory[i].Fleets.Count);
            for (int f = 0; f < referenceHistory[i].Fleets.Count; f++)
            {
                Assert.Equal(referenceHistory[i].Fleets[f].Ships, migratedHistory[i].Fleets[f].Ships);
            }

            Assert.Equal(referenceHistory[i].ActiveMissiles, migratedHistory[i].ActiveMissiles);
        }

        Assert.Equal(referenceSession.CaptureRadarSnapshot().Outcome, finalMigratedSnapshot.Outcome);

        IReadOnlyList<IDomainEvent> migrationEvents = await proxy.DrainMigrationEventsAsync();
        Assert.Equal(2, migrationEvents.Count);
        Assert.Empty(await proxy.DrainMigrationEventsAsync());

        // Attempting migration to a stopped worker fails safely while preserving the game on worker1.
        await worker2.SoftStopAsync();
        DomainResult<BattleSessionMigratedEvent> toStoppedResult = await proxy.MigrateToAsync(worker2);
        Assert.True(toStoppedResult.IsFailure);
        Assert.Equal("Execution.TargetWorkerNotRunning", toStoppedResult.Error.Code);

        // Operations against a stopped owner fail cleanly with Execution.WorkerUnavailable.
        await worker1.SoftStopAsync();
        Assert.Equal("Execution.WorkerUnavailable", (await proxy.StepTickAsync()).Error!.Code);
        Assert.Equal("Execution.WorkerUnavailable", (await proxy.SubmitCommandAsync(fleet1, new MoveShipCommand(ship1))).Error!.Code);
        Assert.Equal("Execution.WorkerUnavailable", (await proxy.MigrateToAsync(worker2)).Error!.Code);
        await Assert.ThrowsAsync<InvalidOperationException>(() => proxy.GetSnapshotAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => proxy.DrainMigrationEventsAsync());
    }

    [Fact]
    public async Task MutualPingPongMigrationStress_WorkerAAndWorkerBNeverDeadlockOrLoseCommands()
    {
        FixedTimeProvider clock = new(BaseUtc);
        WorkerOptions boundedOptions = WorkerOptions.Create(
            inputQueueCapacity: 4,
            maxInputBatchSize: 2,
            maxMessagesPerGameQuantum: 2,
            maxForwardingHops: 16,
            idleWaitTimeout: TimeSpan.FromMilliseconds(2),
            orphanIdleTimeout: TimeSpan.FromMinutes(5)).Value;

        using BattleWorker workerA = new("worker-A", clock, boundedOptions);
        using BattleWorker workerB = new("worker-B", clock, boundedOptions);

        (BattleSession session1, Dictionary<FleetId, QueuedBotCommandSource> sources1) =
            ExecutionPrimitivesAndSchedulerTests.CreateTestSession(SessionId.New(), maxTicks: 200);
        (BattleSession session2, Dictionary<FleetId, QueuedBotCommandSource> sources2) =
            ExecutionPrimitivesAndSchedulerTests.CreateTestSession(SessionId.New(), maxTicks: 200);

        BattleSessionExecutionProxy proxy1 = await BattleSessionExecutionProxy.AttachAsync(
            new GameActor(session1, sources1, BaseUtc),
            workerA);
        BattleSessionExecutionProxy proxy2 = await BattleSessionExecutionProxy.AttachAsync(
            new GameActor(session2, sources2, BaseUtc),
            workerB);

        const int rounds = 20;
        using Barrier startBarrier = new(2);

        Task game1Loop = Task.Factory.StartNew(
            async () =>
            {
                startBarrier.SignalAndWait();
                for (int i = 0; i < rounds; i++)
                {
                    BattleWorker target = i % 2 == 0 ? workerB : workerA;
                    DomainResult<BattleSessionMigratedEvent> mig = await proxy1.MigrateToAsync(target);
                    Assert.True(mig.IsSuccess);
                    DomainResult<TickExecutionReport> step = await proxy1.StepTickAsync();
                    Assert.True(step.IsSuccess);
                }
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default).Unwrap();

        Task game2Loop = Task.Factory.StartNew(
            async () =>
            {
                startBarrier.SignalAndWait();
                for (int i = 0; i < rounds; i++)
                {
                    BattleWorker target = i % 2 == 0 ? workerA : workerB;
                    DomainResult<BattleSessionMigratedEvent> mig = await proxy2.MigrateToAsync(target);
                    Assert.True(mig.IsSuccess);
                    DomainResult<TickExecutionReport> step = await proxy2.StepTickAsync();
                    Assert.True(step.IsSuccess);
                }
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default).Unwrap();

        await Task.WhenAll(game1Loop, game2Loop).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(rounds, (await proxy1.GetSnapshotAsync()).TickNumber);
        Assert.Equal(rounds, (await proxy2.GetSnapshotAsync()).TickNumber);
        Assert.Equal(rounds, proxy1.MigrationGeneration);
        Assert.Equal(rounds, proxy2.MigrationGeneration);

        await workerA.SoftStopAsync().WaitAsync(TimeSpan.FromSeconds(5));
        await workerB.SoftStopAsync().WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task StaleMigrationForwardingCancellationRelayShutdownAndBackpressure_WorkDeterministically()
    {
        FixedTimeProvider clock = new(BaseUtc);
        WorkerOptions smallOptions = WorkerOptions.Create(
            inputQueueCapacity: 2,
            maxInputBatchSize: 2,
            maxMessagesPerGameQuantum: 1,
            maxForwardingHops: 4,
            idleWaitTimeout: TimeSpan.FromMilliseconds(2),
            orphanIdleTimeout: TimeSpan.FromMinutes(5)).Value;

        using BattleWorker worker1 = new("worker-1", clock, smallOptions);
        using BattleWorker worker2 = new("worker-2", clock, smallOptions);
        using BattleWorker worker3 = new("worker-3", clock, smallOptions);

        // Verify polymorphic state Kind properties.
        Assert.Equal(WorkerStateKind.MovingTo, WorkerStates.CreateMoveTo(worker2).Kind);
        Assert.Equal(WorkerStateKind.SoftStopping, WorkerStates.CreateSoftStop().Kind);
        Assert.Equal(WorkerStateKind.HardStopping, WorkerStates.CreateHardStop().Kind);

        // 1. Stale task arrival on worker1 AFTER migration to worker2 -> forwards via GameMigrationProxy
        // for StepTick, MigrateTo, and EnqueueActorMessage (including path-compressed resolver branches).
        SessionId sessionId = SessionId.New();
        using BattleExecutionServer server = new(clock, WorkerOptions.Create(16, 4, 2, 8, TimeSpan.FromMilliseconds(2), TimeSpan.FromMinutes(5)).Value, initialWorkerCount: 3);
        BattleWorker srvW1 = server.GetWorker("worker-1");
        BattleWorker srvW2 = server.GetWorker("worker-2");
        BattleWorker srvW3 = server.GetWorker("worker-3");

        (BattleSession session, Dictionary<FleetId, QueuedBotCommandSource> sources) =
            ExecutionPrimitivesAndSchedulerTests.CreateTestSession(sessionId, maxTicks: 50);
        BattleSessionExecutionProxy proxy = await server.RegisterGameAsync(new GameActor(session, sources, BaseUtc), preferredWorkerId: "worker-1");

        // Block srvW1 so MigrateTo(srvW2) + trailing stale tasks queue behind it on srvW1.
        using ManualResetEventSlim releaseSrvW1 = new(false);
        using ManualResetEventSlim srvW1Blocked = new(false);
        Task blockSrvW1 = srvW1.EnqueueControlTask(_ =>
        {
            srvW1Blocked.Set();
            releaseSrvW1.Wait(TimeSpan.FromSeconds(5));
        });
        Assert.True(srvW1Blocked.Wait(TimeSpan.FromSeconds(5)));

        Task<DomainResult<BattleSessionMigratedEvent>> mig1To2 = proxy.MigrateToAsync(srvW2);
        Task<DomainResult<TickExecutionReport>> staleStep = proxy.StepTickAsync();
        DomainResult staleUserMsg = server.TrySubmitUserMessage(sessionId, new AdvanceTickMessage(1));
        Task<DomainResult<BattleSessionMigratedEvent>> staleMigTo3 = proxy.MigrateToAsync(srvW3);
        Assert.True(staleUserMsg.IsSuccess);

        releaseSrvW1.Set();
        await blockSrvW1.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True((await mig1To2.WaitAsync(TimeSpan.FromSeconds(5))).IsSuccess);
        Assert.True((await staleStep.WaitAsync(TimeSpan.FromSeconds(5))).IsSuccess);
        Assert.True((await staleMigTo3.WaitAsync(TimeSpan.FromSeconds(5))).IsSuccess);
        Assert.Equal("worker-3", proxy.CurrentWorkerId);

        // Exercise GameMigrationProxy resolver returning currentWorker (fallback to TargetWorker) and different worker.
        await srvW1.EnqueueControlTask(ctx =>
        {
            GameMigrationProxy selfResolverProxy = new(sessionId, srvW2, generation: 99, () => srvW1);
            ProbeSessionTask probeSelf = new(sessionId, 0);
            Assert.True(selfResolverProxy.TryForward(probeSelf, ctx));

            GameMigrationProxy compressedProxy = new(sessionId, srvW2, generation: 99, () => srvW3);
            ProbeSessionTask probeCompressed = new(sessionId, 0);
            Assert.True(compressedProxy.TryForward(probeCompressed, ctx));
        }).WaitAsync(TimeSpan.FromSeconds(5));

        // 2. MoveTo forwarding of AcceptMigratedGameTask (exercises AcceptMigratedGameTask.WithIncrementedHop + TargetSessionId + HopCount)
        // AND MoveTo with blocked target (exercises MoveTo relay yield).
        await worker2.TransitionToMoveToAsync(worker3).WaitAsync(TimeSpan.FromSeconds(5));
        (BattleSession evacSession, Dictionary<FleetId, QueuedBotCommandSource> evacSources) =
            ExecutionPrimitivesAndSchedulerTests.CreateTestSession(SessionId.New(), maxTicks: 10);
        GameActor rawActorNoCallback = new(evacSession, evacSources, BaseUtc);
        await worker1.EnqueueControlTask(ctx => ctx.Scheduler.RegisterGame(rawActorNoCallback)).WaitAsync(TimeSpan.FromSeconds(5));

        // Block worker3 briefly so MoveTo on worker2 buffers into outbound relays and yields.
        using ManualResetEventSlim releaseW3 = new(false);
        using ManualResetEventSlim w3Blocked = new(false);
        Task blockW3 = worker3.EnqueueControlTask(_ =>
        {
            w3Blocked.Set();
            releaseW3.Wait(TimeSpan.FromSeconds(5));
        });
        Assert.True(w3Blocked.Wait(TimeSpan.FromSeconds(5)));

        // Fill worker3 queue (capacity=2) so worker2's MoveTo hits outbound relay yield while worker1 SoftStops/evacuates!
        ProbeSessionTask filler1 = new(SessionId.New(), 0);
        ProbeSessionTask filler2 = new(SessionId.New(), 0);
        Assert.True(worker3.TaskWriter.TryEnqueue(filler1));
        Assert.True(worker3.TaskWriter.TryEnqueue(filler2));

        Task softStopW1 = worker1.SoftStopAsync(evacuationTarget: worker2);
        await Task.Delay(25);
        releaseW3.Set();
        await Task.WhenAll(blockW3, softStopW1).WaitAsync(TimeSpan.FromSeconds(5));
        await worker2.SoftStopAsync().WaitAsync(TimeSpan.FromSeconds(5));
        await worker3.EnqueueControlTask(static _ => { }).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, worker3.Scheduler.TotalGameCount);

        // 3. HardStop cancellation of ControlWorkerTask, DelegateSessionTask, MigrateSessionTask, EnqueueActorMessageTask,
        // AcceptMigratedGameTask (both with and without completionSource), and buffered outbound relays!
        using BattleWorker cancelHost = new("cancel-host", clock, WorkerOptions.Create(16, 4, 2, 4, TimeSpan.FromMilliseconds(2), TimeSpan.FromMinutes(5)).Value);
        using BattleWorker blockedTarget = new("blocked-target", clock, WorkerOptions.Create(1, 1, 1, 4, TimeSpan.FromMilliseconds(2), TimeSpan.FromMinutes(5)).Value);
        (BattleSession cSession, Dictionary<FleetId, QueuedBotCommandSource> cSources) =
            ExecutionPrimitivesAndSchedulerTests.CreateTestSession(SessionId.New(), maxTicks: 10);
        BattleSessionExecutionProxy cancelProxy = await BattleSessionExecutionProxy.AttachAsync(
            new GameActor(cSession, cSources, BaseUtc),
            cancelHost);

        // Block blockedTarget and fill its 1-slot queue.
        using ManualResetEventSlim releaseBlockedTarget = new(false);
        using ManualResetEventSlim blockedTargetHeld = new(false);
        Task holdBlockedTarget = blockedTarget.EnqueueControlTask(_ =>
        {
            blockedTargetHeld.Set();
            releaseBlockedTarget.Wait(TimeSpan.FromSeconds(5));
        });
        Assert.True(blockedTargetHeld.Wait(TimeSpan.FromSeconds(5)));
        Assert.True(blockedTarget.TaskWriter.TryEnqueue(new ProbeSessionTask(SessionId.New(), 0)));

        // Block cancelHost so queued tasks AND outbound relays sit waiting when HardStop hits!
        using ManualResetEventSlim releaseCancelHost = new(false);
        using ManualResetEventSlim cancelHostHeld = new(false);
        Task holdCancelHost = cancelHost.EnqueueControlTask(ctx =>
        {
            // Park a relay item onto full blockedTarget (will be cancelled by CancelRemainingTasks on HardStop!).
            ctx.ForwardNonBlocking(blockedTarget, new ProbeSessionTask(SessionId.New(), 0));
            cancelHostHeld.Set();
            releaseCancelHost.Wait(TimeSpan.FromSeconds(5));
        });
        Assert.True(cancelHostHeld.Wait(TimeSpan.FromSeconds(5)));

        Task cancelledControl = cancelHost.EnqueueControlTask(static _ => { });
        Task<DomainResult<TickExecutionReport>> cancelledStep = cancelProxy.StepTickAsync();
        Task<DomainResult<BattleSessionMigratedEvent>> cancelledMig = cancelProxy.MigrateToAsync(worker3);
        Assert.Throws<ArgumentNullException>(() => cancelProxy.TryEnqueueMessage(null!));
        Assert.True(cancelProxy.TryEnqueueMessage(new AdvanceTickMessage(1)).IsSuccess);

        Task hardStopCancelHost = cancelHost.HardStopAsync();
        releaseCancelHost.Set();
        await Task.WhenAll(holdCancelHost, hardStopCancelHost).WaitAsync(TimeSpan.FromSeconds(5));

        await Assert.ThrowsAsync<OperationCanceledException>(() => cancelledControl);
        Assert.Equal("Execution.Cancelled", (await cancelledStep).Error!.Code);
        Assert.Equal("Execution.MigrationCancelled", (await cancelledMig).Error!.Code);

        // 4. FlushOutboundRelays cancelling buffered AcceptMigratedGameTask (both with and without completion) when target stops mid-relay!
        using BattleWorker relaySrc = new("relay-src", clock, WorkerOptions.Create(16, 4, 2, 4, TimeSpan.FromMilliseconds(2), TimeSpan.FromMinutes(5)).Value);
        (BattleSession rSession, Dictionary<FleetId, QueuedBotCommandSource> rSources) =
            ExecutionPrimitivesAndSchedulerTests.CreateTestSession(SessionId.New(), maxTicks: 10);
        BattleSessionExecutionProxy relayProxy = await BattleSessionExecutionProxy.AttachAsync(
            new GameActor(rSession, rSources, BaseUtc),
            relaySrc);

        // Start migration from relaySrc -> blockedTarget (whose 1-slot queue is full, so AcceptMigratedGameTask parks in relaySrc._outboundRelays!).
        Task<DomainResult<BattleSessionMigratedEvent>> relayMig = relayProxy.MigrateToAsync(blockedTarget);
        await SpinWaitUntilAsync(() => relaySrc.PendingRelayCount > 0, TimeSpan.FromSeconds(5));

        // Also evacuate a second raw actor without callback into blockedTarget's full queue, then HardStop blockedTarget!
        (BattleSession rSession2, Dictionary<FleetId, QueuedBotCommandSource> rSources2) =
            ExecutionPrimitivesAndSchedulerTests.CreateTestSession(SessionId.New(), maxTicks: 10);
        await relaySrc.EnqueueControlTask(ctx =>
        {
            ctx.Scheduler.RegisterGame(new GameActor(rSession2, rSources2, BaseUtc));
        }).WaitAsync(TimeSpan.FromSeconds(5));

        Task softStopRelaySrc = relaySrc.SoftStopAsync(evacuationTarget: blockedTarget);
        await Task.Delay(20); // Exercises SoftStop yield while outbound relay target is full!

        Task stopBlockedTarget = blockedTarget.HardStopAsync();
        releaseBlockedTarget.Set();
        await Task.WhenAll(holdBlockedTarget, stopBlockedTarget, softStopRelaySrc).WaitAsync(TimeSpan.FromSeconds(5));
        DomainResult<BattleSessionMigratedEvent> cancelledRelayMig = await relayMig.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("Execution.MigrationCancelled", cancelledRelayMig.Error!.Code);

        // 5. TrySubmitToOwner backpressure exhaustion (worker queue full for all MaxEnqueueAttempts) & orphan Migrate/UserMsg SessionNotFound.
        using BattleWorker saturatedWorker = new("sat-worker", clock, WorkerOptions.Create(1, 1, 1, 4, TimeSpan.FromMilliseconds(2), TimeSpan.FromMilliseconds(20)).Value);
        (BattleSession satSession, Dictionary<FleetId, QueuedBotCommandSource> satSources) =
            ExecutionPrimitivesAndSchedulerTests.CreateTestSession(SessionId.New(), maxTicks: 10);
        BattleSessionExecutionProxy satProxy = await BattleSessionExecutionProxy.AttachAsync(
            new GameActor(satSession, satSources, BaseUtc),
            saturatedWorker);

        // Evict satSession as orphan, then hit MigrateSessionTask.OnSessionNotFound and EnqueueActorMessageTask.OnSessionNotFound.
        clock.Advance(TimeSpan.FromSeconds(1));
        await SpinWaitUntilAsync(() => saturatedWorker.EvictedOrphanCount >= 1, TimeSpan.FromSeconds(5));
        Assert.Equal("Execution.SessionNotFound", (await satProxy.MigrateToAsync(worker3)).Error!.Code);
        long processedBefore = saturatedWorker.ProcessedTaskCount;
        Assert.True(satProxy.TryEnqueueMessage(new AdvanceTickMessage(1)).IsSuccess);
        await SpinWaitUntilAsync(() => saturatedWorker.ProcessedTaskCount > processedBefore, TimeSpan.FromSeconds(5));

        // Block saturatedWorker and fill its 1-slot mailbox to force TrySubmitToOwner retry exhaustion.
        using ManualResetEventSlim releaseSat = new(false);
        using ManualResetEventSlim satHeld = new(false);
        Task holdSat = saturatedWorker.EnqueueControlTask(_ =>
        {
            satHeld.Set();
            releaseSat.Wait(TimeSpan.FromSeconds(5));
        });
        Assert.True(satHeld.Wait(TimeSpan.FromSeconds(5)));
        Assert.True(saturatedWorker.TaskWriter.TryEnqueue(new ProbeSessionTask(SessionId.New(), 0)));

        Assert.Equal("Execution.WorkerUnavailable", satProxy.TryEnqueueMessage(new AdvanceTickMessage(1)).Error!.Code);

        releaseSat.Set();
        await holdSat.WaitAsync(TimeSpan.FromSeconds(5));
        await saturatedWorker.SoftStopAsync().WaitAsync(TimeSpan.FromSeconds(5));
        await worker3.SoftStopAsync().WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Worker_FaultIsolationMoveToEvacuationProxyTtlAndServerUnregister_ShouldAllWorkCleanly()
    {
        FixedTimeProvider clock = new(BaseUtc);
        WorkerOptions options = WorkerOptions.Create(
            inputQueueCapacity: 32,
            maxInputBatchSize: 8,
            maxMessagesPerGameQuantum: 4,
            maxForwardingHops: 6,
            idleWaitTimeout: TimeSpan.FromMilliseconds(2),
            orphanIdleTimeout: TimeSpan.FromSeconds(30)).Value;

        using BattleExecutionServer server = new(clock, options, initialWorkerCount: 2);
        BattleWorker worker1 = server.GetWorker("worker-1");
        BattleWorker worker2 = server.GetWorker("worker-2");

        // 1. Fault isolation: a throwing task must fault its own completion without crashing the worker thread!
        Task faultedControl = worker1.EnqueueControlTask(static _ => throw new InvalidOperationException("Synthetic boom"));
        await Assert.ThrowsAsync<OperationCanceledException>(() => faultedControl.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(1L, worker1.FaultedTaskCount);
        Assert.Equal(WorkerStateKind.Running, worker1.StateKind);
        await worker1.EnqueueControlTask(static _ => { }).WaitAsync(TimeSpan.FromSeconds(5));

        // 2. MoveTo must evacuate existing games to target worker so subsequent StepTick succeeds (no SessionNotFound!).
        SessionId sessionId = SessionId.New();
        (BattleSession session, Dictionary<FleetId, QueuedBotCommandSource> sources) =
            ExecutionPrimitivesAndSchedulerTests.CreateTestSession(sessionId, maxTicks: 10);
        GameActor actor = new(session, sources, BaseUtc);
        BattleSessionExecutionProxy proxy = await server.RegisterGameAsync(actor, preferredWorkerId: "worker-1");

        await worker1.TransitionToMoveToAsync(worker2).WaitAsync(TimeSpan.FromSeconds(5));
        await worker1.EnqueueControlTask(static _ => { }).WaitAsync(TimeSpan.FromSeconds(5));
        await worker2.EnqueueControlTask(static _ => { }).WaitAsync(TimeSpan.FromSeconds(5));

        DomainResult<TickExecutionReport> stepAfterMoveTo = await proxy.StepTickAsync();
        Assert.True(stepAfterMoveTo.IsSuccess);
        Assert.Equal("worker-2", proxy.CurrentWorkerId);
        Assert.Equal(1, worker1.ActiveMigrationProxyCount);

        // 3. Endpoint message queued via TrySubmitUserMessage is drained deterministically on StepTickAsync!
        FleetId fleet1 = session.CaptureRadarSnapshot().Fleets[0].FleetId;
        ShipId ship1 = session.CaptureRadarSnapshot().Fleets[0].Ships[0].Id;
        Assert.True(server.TrySubmitUserMessage(
            sessionId,
            new SubmitFleetCommandMessage(fleet1, MoveShipCommand.Create(ship1).Value)).IsSuccess);
        DomainResult<TickExecutionReport> tickWithEndpointCmd = await proxy.StepTickAsync();
        Assert.True(tickWithEndpointCmd.IsSuccess);

        // 4. TTL sweep cleans up expired migration proxies once worker1 returns to Running and clock advances.
        await worker1.TransitionToRunningAsync().WaitAsync(TimeSpan.FromSeconds(5));
        await worker1.EnqueueControlTask(static _ => { }).WaitAsync(TimeSpan.FromSeconds(5));
        // Before expiry: proxy stays installed.
        Assert.Equal(1, worker1.ActiveMigrationProxyCount);

        clock.Advance(TimeSpan.FromSeconds(31));
        await SpinWaitUntilAsync(() => worker1.ActiveMigrationProxyCount == 0, TimeSpan.FromSeconds(5));
        Assert.Equal(0, worker1.ActiveMigrationProxyCount);

        // 5. TryUnregisterSession frees server tracking cleanly (and returns false on second call).
        Assert.True(server.TryUnregisterSession(sessionId));
        Assert.False(server.TryUnregisterSession(sessionId));

        // 6. WorkerScheduler deduplicates rapid re-enqueue of active game (W1 -> W2 -> W1).
        WorkerScheduler dedupScheduler = new(maxMessagesPerQuantum: 2, orphanIdleTimeout: TimeSpan.FromMinutes(5));
        (BattleSession dSession, Dictionary<FleetId, QueuedBotCommandSource> dSources) =
            ExecutionPrimitivesAndSchedulerTests.CreateTestSession(SessionId.New(), maxTicks: 10);
        GameActor dActor = new(dSession, dSources, BaseUtc);
        Assert.True(dActor.MessageWriter.TryEnqueue(new AdvanceTickMessage(1)));
        dedupScheduler.RegisterGame(dActor);
        Assert.True(dedupScheduler.TryRemoveGame(dActor.SessionId, out _));
        dedupScheduler.RegisterGame(dActor);
        Assert.True(dedupScheduler.RunOneQuantum(BaseUtc));
        Assert.False(dedupScheduler.RunOneQuantum(BaseUtc));
    }

    [Fact]
    public async Task StepTickAsync_ShouldDrainPendingActorMessagesDeterministicallyBeforeStepping()
    {
        FixedTimeProvider clock = new(BaseUtc);
        using BattleWorker worker = new("worker-step-drain", clock);

        SessionId sessionId = SessionId.New();
        (BattleSession session, Dictionary<FleetId, QueuedBotCommandSource> sources) =
            ExecutionPrimitivesAndSchedulerTests.CreateTestSession(sessionId, maxTicks: 10);
        GameActor actor = new(session, sources, BaseUtc);
        BattleSessionExecutionProxy proxy = await BattleSessionExecutionProxy.AttachAsync(actor, worker);

        FleetId fleet1 = session.Fleets[0].Id;
        ShipId ship1 = session.Fleets[0].Ships[0].Id;
        Primitives.Vector2D initialPosition = session.Fleets[0].Ships[0].Position;

        // Hold the worker inside a control task so the queued SubmitFleetCommandMessage and StepTickAsync
        // execute back-to-back within the same input batch before WorkerScheduler.RunOneQuantum runs.
        using ManualResetEventSlim workerHeld = new(false);
        using ManualResetEventSlim releaseWorker = new(false);

        Task holdTask = worker.EnqueueControlTask(_ =>
        {
            workerHeld.Set();
            releaseWorker.Wait(TimeSpan.FromSeconds(5));
            Assert.True(actor.MessageWriter.TryEnqueue(
                new SubmitFleetCommandMessage(fleet1, MoveShipCommand.Create(ship1).Value)));
        });

        Assert.True(workerHeld.Wait(TimeSpan.FromSeconds(5)));

        Task<DomainResult<TickExecutionReport>> stepTask = proxy.StepTickAsync();
        releaseWorker.Set();

        await holdTask.WaitAsync(TimeSpan.FromSeconds(5));
        DomainResult<TickExecutionReport> report = await stepTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(report.IsSuccess);
        Assert.Equal(1, report.Value.TickNumber);
        Assert.False(actor.HasPendingMessages);
        Assert.NotEqual(initialPosition, report.Value.RadarSnapshot.Fleets[0].Ships[0].Position);

        await worker.SoftStopAsync().WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task BattleWorker_SoftStop_ShouldIgnoreQueuedStateTransitionAndFinishCleanly()
    {
        FixedTimeProvider clock = new(BaseUtc);
        using BattleWorker worker = new("worker-softstop-monotonic", clock);

        using ManualResetEventSlim held = new(false);
        using ManualResetEventSlim release = new(false);

        Task blocker = worker.EnqueueControlTask(_ =>
        {
            held.Set();
            release.Wait(TimeSpan.FromSeconds(5));
        });
        Assert.True(held.Wait(TimeSpan.FromSeconds(5)));

        // Queue a stale state transition before SoftStop; during SoftStop drain it must NOT overwrite SoftStop.
        Task staleTransition = worker.TransitionToRunningAsync();
        Task softStop = worker.SoftStopAsync();
        release.Set();

        await Task.WhenAll(blocker, staleTransition, softStop).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(WorkerStateKind.Stopped, worker.StateKind);
    }

    [Fact]
    public async Task BattleWorker_FlushOutboundRelays_ShouldPreservePerTargetFifoOrder()
    {
        FixedTimeProvider clock = new(BaseUtc);
        WorkerOptions singleSlotOptions = WorkerOptions.Create(
            inputQueueCapacity: 1,
            maxInputBatchSize: 1,
            maxMessagesPerGameQuantum: 2,
            maxForwardingHops: 4,
            idleWaitTimeout: TimeSpan.FromMilliseconds(2),
            orphanIdleTimeout: TimeSpan.FromMinutes(5)).Value;

        using BattleWorker sender = new("worker-fifo-sender", clock, singleSlotOptions);
        using BattleWorker target = new("worker-fifo-target", clock, singleSlotOptions);

        using ManualResetEventSlim targetHeld = new(false);
        using ManualResetEventSlim releaseTarget = new(false);
        Task targetBlocker = target.EnqueueControlTask(_ =>
        {
            targetHeld.Set();
            releaseTarget.Wait(TimeSpan.FromSeconds(5));
        });
        Assert.True(targetHeld.Wait(TimeSpan.FromSeconds(5)));

        // Fill target's single mailbox slot so all subsequent forwards from sender queue into _outboundRelays.
        ProbeSessionTask slotFiller = new(SessionId.New(), 0);
        Assert.True(target.TaskWriter.TryEnqueue(slotFiller));

        List<int> executionOrder = [];
        TaskCompletionSource firstDone = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource secondDone = new(TaskCreationOptions.RunContinuationsAsynchronously);
        OrderedSessionTask firstRelay = new(SessionId.New(), 1, executionOrder, firstDone);
        OrderedSessionTask secondRelay = new(SessionId.New(), 2, executionOrder, secondDone);

        await sender.EnqueueControlTask(context =>
        {
            context.ForwardNonBlocking(target, firstRelay);
            context.ForwardNonBlocking(target, secondRelay);
        }).WaitAsync(TimeSpan.FromSeconds(5));

        // Let sender execute at least one FlushOutboundRelays pass while target is still full (hits blockedTargets skip path).
        await sender.EnqueueControlTask(static _ => { }).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, sender.PendingRelayCount);

        releaseTarget.Set();
        await Task.WhenAll(targetBlocker, slotFiller.ExecutedThreadTask, firstDone.Task, secondDone.Task)
            .WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal([1, 2], executionOrder);

        await sender.SoftStopAsync().WaitAsync(TimeSpan.FromSeconds(5));
        await target.SoftStopAsync().WaitAsync(TimeSpan.FromSeconds(5));
    }

    private sealed class OrderedSessionTask : ISessionWorkerTask
    {
        private readonly int _sequence;
        private readonly List<int> _orderLog;
        private readonly TaskCompletionSource _done;

        public OrderedSessionTask(SessionId targetSessionId, int sequence, List<int> orderLog, TaskCompletionSource done)
        {
            TargetSessionId = targetSessionId;
            _sequence = sequence;
            _orderLog = orderLog;
            _done = done;
        }

        public SessionId TargetSessionId { get; }

        public int HopCount => 0;

        public void Execute(IWorkerExecutionContext context)
        {
            _orderLog.Add(_sequence);
            _ = _done.TrySetResult();
        }

        public void Cancel(string reason)
        {
            _ = _done.TrySetException(new OperationCanceledException(reason));
        }

        public ISessionWorkerTask WithIncrementedHop()
        {
            return this;
        }
    }

    private static async Task SpinWaitUntilAsync(Func<bool> predicate, TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow.Add(timeout);
        while (!predicate())
        {
            if (DateTime.UtcNow >= deadline)
            {
                throw new TimeoutException("Condition was not met within the allotted timeout.");
            }

            await Task.Delay(5);
        }
    }

    private static async Task SpinWaitUntilAsync(Func<Task<bool>> predicate, TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow.Add(timeout);
        while (!await predicate())
        {
            if (DateTime.UtcNow >= deadline)
            {
                throw new TimeoutException("Condition was not met within the allotted timeout.");
            }

            await Task.Delay(5);
        }
    }

    private sealed class ProbeSessionTask : ISessionWorkerTask
    {
        private readonly TaskCompletionSource<int> _executedThread = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<string> _cancelledReason = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ProbeSessionTask(SessionId targetSessionId, int hopCount)
        {
            TargetSessionId = targetSessionId;
            HopCount = hopCount;
        }

        private ProbeSessionTask(
            SessionId targetSessionId,
            int hopCount,
            TaskCompletionSource<int> executedThread,
            TaskCompletionSource<string> cancelledReason)
        {
            TargetSessionId = targetSessionId;
            HopCount = hopCount;
            _executedThread = executedThread;
            _cancelledReason = cancelledReason;
        }

        public SessionId TargetSessionId { get; }

        public int HopCount { get; }

        public Task<int> ExecutedThreadTask => _executedThread.Task;

        public Task<string> CancelledReasonTask => _cancelledReason.Task;

        public void Execute(IWorkerExecutionContext context)
        {
            _ = _executedThread.TrySetResult(context.CurrentThreadId);
        }

        public void Cancel(string reason)
        {
            _ = _cancelledReason.TrySetResult(reason);
        }

        public ISessionWorkerTask WithIncrementedHop()
        {
            return new ProbeSessionTask(TargetSessionId, HopCount + 1, _executedThread, _cancelledReason);
        }
    }

    [Fact]
    public async Task SoftStop_ShouldNotBeOverwrittenByPendingTransition()
    {
        FixedTimeProvider clock = new(BaseUtc);
        WorkerOptions opts = WorkerOptions.Create(16, 4, 2, 4, TimeSpan.FromMilliseconds(2), TimeSpan.FromMinutes(5)).Value;
        using BattleWorker worker = new("resilient-w", clock, opts);

        // Register a live actor with a valid queued command to confirm normal scheduling alongside SoftStop.
        (BattleSession session, Dictionary<FleetId, QueuedBotCommandSource> sources) =
            ExecutionPrimitivesAndSchedulerTests.CreateTestSession(SessionId.New(), maxTicks: 10);
        GameActor actor = new(session, sources, BaseUtc);
        await worker.EnqueueControlTask(ctx =>
        {
            ctx.Scheduler.RegisterGame(actor);
            _ = actor.MessageWriter.TryEnqueue(new SubmitFleetCommandMessage(session.Fleets[0].Id, MoveShipCommand.Create(session.Fleets[0].Ships[0].Id).Value));
            ctx.Scheduler.NotifyMessageEnqueued(actor);
        }).WaitAsync(TimeSpan.FromSeconds(5));

        // Verify SoftStop wins even if RequestStateTransition(Running) runs concurrently before SoftStop completes.
        using ManualResetEventSlim holdEntered = new(false);
        using ManualResetEventSlim releaseHold = new(false);
        Task holdTask = worker.EnqueueControlTask(ctx =>
        {
            holdEntered.Set();
            releaseHold.Wait(TimeSpan.FromSeconds(5));
            ctx.RequestStateTransition(WorkerStates.CreateRunning());
        });
        Assert.True(holdEntered.Wait(TimeSpan.FromSeconds(5)));

        Task softStop = worker.SoftStopAsync();
        releaseHold.Set();
        await Task.WhenAll(holdTask, softStop).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(WorkerStateKind.Stopped, worker.StateKind);
        Assert.Equal(0, worker.FaultedTaskCount);
    }

    [Fact]
    public async Task Worker_LoopCatch_And_Server_CatchPaths_ShouldStayAliveAndCleanUp()
    {
        FixedTimeProvider clock = new(BaseUtc);
        WorkerOptions opts = WorkerOptions.Create(16, 4, 2, 4, TimeSpan.FromMilliseconds(2), TimeSpan.FromMinutes(5)).Value;

        // Throwing inside a custom TimeProvider during RunSchedulerQuantumAndSweepOrphans triggers RunThreadLoop catch cleanly.
        ThrowingOnceTimeProvider flakyClock = new(BaseUtc);
        using BattleWorker flakyWorker = new("flaky-w", flakyClock, opts);
        flakyClock.ArmThrow();
        await SpinWaitUntilAsync(() => flakyWorker.FaultedTaskCount >= 1, TimeSpan.FromSeconds(5));
        await flakyWorker.SoftStopAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(WorkerStateKind.Stopped, flakyWorker.StateKind);

        // Throwing persistently inside TimeProvider terminates cleanly after MaxConsecutiveLoopFaults (no 100% CPU hang).
        AlwaysThrowingTimeProvider brokenClock = new();
        using BattleWorker brokenWorker = new("broken-w", brokenClock, opts);
        await brokenWorker.SoftStopAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(WorkerStateKind.Stopped, brokenWorker.StateKind);
        Assert.True(brokenWorker.FaultedTaskCount >= 1);

        // Also exercise consecutiveFaults limit while NOT stopping (Running state).
        using BattleWorker brokenRunningWorker = new("broken-run-w", new AlwaysThrowingTimeProvider(), opts);
        await SpinWaitUntilAsync(() => brokenRunningWorker.StateKind == WorkerStateKind.Stopped, TimeSpan.FromSeconds(5));
        Assert.True(brokenRunningWorker.FaultedTaskCount >= 8);

        // Post-registration fault inside AcceptMigratedGameTask (2nd GetUtcNow after RegisterGame) must NOT mark the actor closed.
        // Hold migDst inside a control task while migSrc evacuates so AcceptMigratedGameTask executes before any scheduler quantum.
        ThrowOnCallTimeProvider postRegClock = new(BaseUtc, failOnCall: 2);
        using BattleWorker migSrc = new("mig-src", clock, opts);
        using BattleWorker migDst = new("mig-dst", postRegClock, opts);
        (BattleSession migSession, Dictionary<FleetId, QueuedBotCommandSource> migSources) =
            ExecutionPrimitivesAndSchedulerTests.CreateTestSession(SessionId.New(), maxTicks: 5);
        GameActor migActor = new(migSession, migSources, BaseUtc);
        await migSrc.EnqueueControlTask(ctx => ctx.Scheduler.RegisterGame(migActor)).WaitAsync(TimeSpan.FromSeconds(5));
        using ManualResetEventSlim dstHoldEntered = new(false);
        using ManualResetEventSlim dstHoldRelease = new(false);
        Task dstHold = migDst.EnqueueControlTask(_ =>
        {
            dstHoldEntered.Set();
            dstHoldRelease.Wait(TimeSpan.FromSeconds(5));
        });
        Assert.True(dstHoldEntered.Wait(TimeSpan.FromSeconds(5)));
        await migSrc.SoftStopAsync(evacuationTarget: migDst).WaitAsync(TimeSpan.FromSeconds(5));
        postRegClock.Arm();
        dstHoldRelease.Set();
        await dstHold.WaitAsync(TimeSpan.FromSeconds(5));
        await SpinWaitUntilAsync(() => migDst.FaultedTaskCount >= 1, TimeSpan.FromSeconds(5));
        int dstGameCount = await migDst.EnqueueControlQuery(static ctx => ctx.Scheduler.TotalGameCount).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, dstGameCount);
        Assert.False(migActor.IsClosed);

        // Also cover BattleExecutionServer.RegisterGameAsync catch when AttachAsync throws on a stopped worker.
        using BattleExecutionServer server = new(clock, opts, initialWorkerCount: 1);
        await server.GetWorker("worker-1").SoftStopAsync().WaitAsync(TimeSpan.FromSeconds(5));
        SessionId failedId = SessionId.New();
        (BattleSession failSession, Dictionary<FleetId, QueuedBotCommandSource> failSources) =
            ExecutionPrimitivesAndSchedulerTests.CreateTestSession(failedId, maxTicks: 5);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            server.RegisterGameAsync(new GameActor(failSession, failSources, BaseUtc), preferredWorkerId: "worker-1"));
        server.AddWorker("worker-2");
        Assert.NotNull(await server.RegisterGameAsync(new GameActor(failSession, failSources, BaseUtc), preferredWorkerId: "worker-2"));
    }

    private sealed class ThrowOnCallTimeProvider(DateTimeOffset initialUtc, int failOnCall) : TimeProvider
    {
        private int _armed;
        private int _callCount;

        public void Arm() => Interlocked.Exchange(ref _armed, 1);

        public override DateTimeOffset GetUtcNow()
        {
            if (Volatile.Read(ref _armed) != 0 && Interlocked.Increment(ref _callCount) == failOnCall)
            {
                throw new InvalidOperationException("Post-registration clock fault.");
            }

            return initialUtc;
        }
    }

    private sealed class AlwaysThrowingTimeProvider : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => throw new InvalidOperationException("Permanent clock fault.");
    }

    private sealed class ThrowingOnceTimeProvider(DateTimeOffset initialUtc) : TimeProvider
    {
        private int _armed;

        public void ArmThrow() => Interlocked.Exchange(ref _armed, 1);

        public override DateTimeOffset GetUtcNow()
        {
            if (Interlocked.Exchange(ref _armed, 0) == 1)
            {
                throw new InvalidOperationException("Simulated scheduler clock fault.");
            }

            return initialUtc;
        }
    }
}
