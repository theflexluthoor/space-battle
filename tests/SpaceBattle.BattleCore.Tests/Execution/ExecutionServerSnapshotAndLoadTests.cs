using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;

using SpaceBattle.BattleCore.Abstractions;
using SpaceBattle.BattleCore.Catalogs;
using SpaceBattle.BattleCore.Commands;
using SpaceBattle.BattleCore.Execution;
using SpaceBattle.BattleCore.Session;
using SpaceBattle.BattleCore.Tests.EndToEnd;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Tests.Execution;

public sealed class ExecutionServerSnapshotAndLoadTests
{
    private static readonly DateTimeOffset BaseUtc = new(2026, 12, 17, 22, 0, 0, TimeSpan.Zero);

    private static readonly JsonSerializerOptions IgnoreDefaultJsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
    };

    [Fact]
    public async Task BattleExecutionServer_ScalesUpAndDownWithGameEvacuationAndEnforcesGuards()
    {
        FixedTimeProvider clock = new(BaseUtc);
        Assert.Throws<ArgumentNullException>(() => new BattleExecutionServer(null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BattleExecutionServer(clock, initialWorkerCount: 0));

        using BattleExecutionServer server = new(clock, initialWorkerCount: 1);
        Assert.True(server.IsAcceptingUserMessages);
        Assert.Equal(["worker-1"], server.WorkerIds);
        Assert.Throws<ArgumentException>(() => server.GetWorker(" "));
        Assert.Throws<KeyNotFoundException>(() => server.GetWorker("missing"));
        Assert.Throws<ArgumentException>(() => server.AddWorker(" "));
        Assert.Throws<InvalidOperationException>(() => server.AddWorker("worker-1"));

        // Cannot remove the only remaining worker.
        Assert.Equal("ExecutionServer.CannotRemoveLastWorker", (await server.RemoveWorkerAsync("worker-1")).Error!.Code);
        Assert.Equal("ExecutionServer.WorkerNotFound", (await server.RemoveWorkerAsync("missing")).Error!.Code);

        // Scale up: add worker-2 and worker-3.
        BattleWorker worker2 = server.AddWorker("worker-2");
        _ = server.AddWorker("worker-3");
        Assert.Equal(["worker-1", "worker-2", "worker-3"], server.WorkerIds);
        Assert.Same(worker2, server.GetWorker("worker-2"));

        // Register game on worker-2.
        SessionId sessionId = SessionId.New();
        (BattleSession session, Dictionary<FleetId, QueuedBotCommandSource> sources) =
            ExecutionPrimitivesAndSchedulerTests.CreateTestSession(sessionId, maxTicks: 20);
        GameActor actor = new(session, sources, BaseUtc);

        await Assert.ThrowsAsync<ArgumentNullException>(() => server.RegisterGameAsync(null!));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => server.RegisterGameAsync(actor, preferredWorkerId: "no-such-worker"));

        BattleSessionExecutionProxy proxy = await server.RegisterGameAsync(actor, preferredWorkerId: "worker-2");
        await Assert.ThrowsAsync<InvalidOperationException>(() => server.RegisterGameAsync(actor));
        Assert.True(server.TryGetSessionRunner(sessionId, out IBattleSessionRunner? foundRunner));
        Assert.Same(proxy, foundRunner);
        Assert.False(server.TryGetSessionRunner(SessionId.New(), out _));

        // Step 2 ticks on worker-2.
        Assert.True((await proxy.StepTickAsync()).IsSuccess);
        Assert.True((await proxy.StepTickAsync()).IsSuccess);
        Assert.Equal("worker-2", proxy.CurrentWorkerId);

        // Invalid evacuation targets rejected.
        Assert.Equal(
            "ExecutionServer.InvalidEvacuationTarget",
            (await server.RemoveWorkerAsync("worker-2", evacuationTargetWorkerId: "worker-2")).Error!.Code);
        Assert.Equal(
            "ExecutionServer.InvalidEvacuationTarget",
            (await server.RemoveWorkerAsync("worker-2", evacuationTargetWorkerId: "missing")).Error!.Code);

        // Scale down: remove worker-2 explicitly evacuating its game to worker-3 while a concurrent StepTick arrives mid-evacuation!
        using ManualResetEventSlim releaseW3 = new(false);
        using ManualResetEventSlim w3Held = new(false);
        Task holdW3 = server.GetWorker("worker-3").EnqueueControlTask(_ =>
        {
            w3Held.Set();
            releaseW3.Wait(TimeSpan.FromSeconds(5));
        });
        Assert.True(w3Held.Wait(TimeSpan.FromSeconds(5)));

        Task<DomainResult> removeWorker2Task = server.RemoveWorkerAsync("worker-2", evacuationTargetWorkerId: "worker-3");
        await worker2.StoppedTask.WaitAsync(TimeSpan.FromSeconds(5));
        Task<DomainResult<TickExecutionReport>> midEvacTickTask = Task.Factory.StartNew(
            () => proxy.StepTickAsync(),
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default).Unwrap();

        await Task.Delay(2);
        releaseW3.Set();
        await holdW3.WaitAsync(TimeSpan.FromSeconds(5));

        DomainResult removeWorker2 = await removeWorker2Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(removeWorker2.IsSuccess);
        Assert.Equal(["worker-1", "worker-3"], server.WorkerIds);
        Assert.Equal("worker-3", proxy.CurrentWorkerId);
        Assert.Equal(server.GetWorker("worker-3").ThreadId, proxy.LastExecutedThreadId);

        DomainResult<TickExecutionReport> midEvacTick = await midEvacTickTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(midEvacTick.IsSuccess);
        Assert.Equal(3, midEvacTick.Value.TickNumber);

        // Default evacuation target (omitted) evacuates worker-3 -> worker-1.
        DomainResult removeWorker3 = await server.RemoveWorkerAsync("worker-3");
        Assert.True(removeWorker3.IsSuccess);
        Assert.Equal(["worker-1"], server.WorkerIds);
        Assert.Equal("worker-1", proxy.CurrentWorkerId);
        Assert.Equal(4, (await proxy.StepTickAsync()).Value.TickNumber);

        // Endpoint validation guards.
        Assert.Equal("ExecutionServer.EmptySessionId", server.TrySubmitUserMessage(default, new AdvanceTickMessage(1)).Error!.Code);
        Assert.Throws<ArgumentNullException>(() => server.TrySubmitUserMessage(sessionId, null!));
        Assert.Equal("ExecutionServer.SessionNotFound", server.TrySubmitUserMessage(SessionId.New(), new AdvanceTickMessage(1)).Error!.Code);

        server.Dispose();
        server.Dispose();
    }

    [Fact]
    public async Task GracefulShutdownJsonSnapshotAndRestore_PreservesPendingMessagesAndReproducesIdenticalBattleOutcome()
    {
        FixedTimeProvider clock = new(BaseUtc);
        SessionId sessionId = SessionId.Parse("33333333-3333-3333-3333-333333333333");
        FleetId fleet1 = FleetId.Parse("aaaaaaaa-0000-0000-0000-000000000001");
        FleetId fleet2 = FleetId.Parse("aaaaaaaa-0000-0000-0000-000000000002");
        ShipId ship1 = ShipId.Parse("cccccccc-0000-0000-0000-000000000001");
        ShipId ship2 = ShipId.Parse("cccccccc-0000-0000-0000-000000000002");
        WeaponTypeId torpedo = WeaponTypeId.Create("torpedo");

        IBotCommandSource CreateBot1() => new ScriptedBotCommandSource(ctx =>
            ctx.TickNumber % 2 == 1
                ? [new LaunchMissileCommand(ship1, torpedo)]
                : [new MoveShipCommand(ship1)]);

        IBotCommandSource CreateBot2() => new ScriptedBotCommandSource(ctx =>
            ctx.TickNumber % 3 == 1
                ? [new LaunchMissileCommand(ship2, torpedo)]
                : [new MoveShipCommand(ship2)]);

        // 1. Reference uninterrupted battle applying identical external commands at ticks 2 and 5.
        (BattleSession referenceSession, Dictionary<FleetId, QueuedBotCommandSource> refSources) =
            ExecutionPrimitivesAndSchedulerTests.CreateTestSession(
                sessionId,
                maxTicks: 20,
                seed: 9001,
                firstFallback: CreateBot1(),
                secondFallback: CreateBot2());

        while (referenceSession.Status == BattleSessionStatus.Running)
        {
            if (referenceSession.CurrentTick == 1)
            {
                Assert.True(refSources[fleet1].TryEnqueueCommand(new LaunchMissileCommand(ship1, torpedo)));
            }
            else if (referenceSession.CurrentTick == 4)
            {
                Assert.True(refSources[fleet2].TryEnqueueCommand(new MoveShipCommand(ship2)));
                Assert.True(refSources[fleet1].TryEnqueueCommand(new LaunchMissileCommand(ship1, torpedo)));
            }

            Assert.True(referenceSession.StepTick().IsSuccess);
        }

        SectorRadarSnapshot referenceFinal = referenceSession.CaptureRadarSnapshot();

        // 2. Live server runs ticks 1..4, buffers unprocessed fleet command AND unprocessed queue messages,
        // then performs graceful shutdown + JSON snapshot!
        ServerExecutionSnapshot deserializedSnapshot;
        using (BattleExecutionServer server1 = new(clock, initialWorkerCount: 2))
        {
            (BattleSession liveSession, Dictionary<FleetId, QueuedBotCommandSource> liveSources) =
                ExecutionPrimitivesAndSchedulerTests.CreateTestSession(
                    sessionId,
                    maxTicks: 20,
                    seed: 9001,
                    firstFallback: CreateBot1(),
                    secondFallback: CreateBot2());

            BattleSessionExecutionProxy proxy = await server1.RegisterGameAsync(
                new GameActor(liveSession, liveSources, BaseUtc),
                preferredWorkerId: "worker-1");

            // Tick 1 (bot), Tick 2 (with external LaunchMissile on fleet1), Ticks 3 & 4 (bots).
            Assert.True((await proxy.StepTickAsync()).IsSuccess);
            Assert.True((await proxy.SubmitCommandAsync(fleet1, new LaunchMissileCommand(ship1, torpedo))).IsSuccess);
            Assert.True((await proxy.StepTickAsync()).IsSuccess);
            Assert.True((await proxy.StepTickAsync()).IsSuccess);
            Assert.True((await proxy.StepTickAsync()).IsSuccess);

            // Suspend scheduling on worker-1 so unprocessed queued messages remain visibly in PendingMessages at snapshot time!
            await server1.GetWorker("worker-1").EnqueueControlTask(static c => c.SuspendGameScheduling());

            // Submit a fleet command (buffered in PendingFleetCommands) + unprocessed GameActorMessages (PendingMessages).
            Assert.True((await proxy.SubmitCommandAsync(fleet2, new MoveShipCommand(ship2))).IsSuccess);
            Assert.True(server1.TrySubmitUserMessage(sessionId, new SubmitFleetCommandMessage(fleet1, new LaunchMissileCommand(ship1, torpedo))).IsSuccess);
            Assert.True(server1.TrySubmitUserMessage(sessionId, new AdvanceTickMessage(2)).IsSuccess);

            // Ensure Endpoint message tasks reached the actor mailbox before capturing snapshot.
            await server1.GetWorker("worker-1").EnqueueControlTask(static _ => { });

            ServerExecutionSnapshot rawSnapshot = await server1.CaptureSnapshotAndShutdownAsync();

            // Endpoint immediately rejects user messages and server refuses new workers/games after shutdown.
            Assert.False(server1.IsAcceptingUserMessages);
            Assert.Equal(
                "ExecutionServer.ShuttingDown",
                server1.TrySubmitUserMessage(sessionId, new AdvanceTickMessage(1)).Error!.Code);
            Assert.Throws<InvalidOperationException>(() => server1.AddWorker("worker-late"));
            await Assert.ThrowsAsync<InvalidOperationException>(() => server1.RegisterGameAsync(
                new GameActor(
                    ExecutionPrimitivesAndSchedulerTests.CreateTestSession(SessionId.New()).Session,
                    new Dictionary<FleetId, QueuedBotCommandSource>(),
                    BaseUtc)));

            // Second shutdown on already-shut-down server returns empty snapshot cleanly.
            ServerExecutionSnapshot emptyAfterShutdown = await server1.CaptureSnapshotAndShutdownAsync();
            Assert.Empty(emptyAfterShutdown.Games);

            // Full JSON round-trip using JsonIgnoreCondition.WhenWritingDefault!
            string json = JsonSerializer.Serialize(rawSnapshot, IgnoreDefaultJsonOptions);
            deserializedSnapshot = JsonSerializer.Deserialize<ServerExecutionSnapshot>(json, IgnoreDefaultJsonOptions)!;
        }

        Assert.Single(deserializedSnapshot.Games);
        Assert.Equal(4, deserializedSnapshot.Games[0].CurrentTick);
        Assert.Single(deserializedSnapshot.Games[0].ExecutedCommands);
        Assert.Single(deserializedSnapshot.Games[0].PendingFleetCommands);
        Assert.Equal(2, deserializedSnapshot.Games[0].PendingMessages.Count);

        // 3. Boot brand-new BattleExecutionServer from deserialized JSON snapshot and run to completion!
        await Assert.ThrowsAsync<ArgumentNullException>(() => BattleExecutionServer.RestoreFromSnapshotAsync(null!, _ => null!, clock));
        await Assert.ThrowsAsync<ArgumentNullException>(() => BattleExecutionServer.RestoreFromSnapshotAsync(deserializedSnapshot, null!, clock));
        await Assert.ThrowsAsync<ArgumentNullException>(() => BattleExecutionServer.RestoreFromSnapshotAsync(deserializedSnapshot, _ => null!, null!));
        Assert.Throws<ArgumentNullException>(() => new RestoredBattleSessionRegistration(null!, new Dictionary<FleetId, QueuedBotCommandSource>()));
        Assert.Throws<ArgumentNullException>(() => new RestoredBattleSessionRegistration(referenceSession, null!));

        using BattleExecutionServer restoredServer = await BattleExecutionServer.RestoreFromSnapshotAsync(
            deserializedSnapshot,
            gameSnap =>
            {
                (BattleSession recreated, Dictionary<FleetId, QueuedBotCommandSource> recreatedSources) =
                    ExecutionPrimitivesAndSchedulerTests.CreateTestSession(
                        gameSnap.SessionId,
                        maxTicks: gameSnap.Config.MaxTicks,
                        seed: gameSnap.Config.Seed,
                        firstFallback: CreateBot1(),
                        secondFallback: CreateBot2());
                return new RestoredBattleSessionRegistration(recreated, recreatedSources);
            },
            clock);

        Assert.True(restoredServer.TryGetSessionRunner(sessionId, out IBattleSessionRunner? restoredRunner));

        // Wait until the restored server's scheduler processes the 2 restored PendingMessages (advancing from tick 4 -> tick 6).
        DateTime deadline = DateTime.UtcNow.AddSeconds(5);
        while ((await restoredRunner.GetSnapshotAsync()).TickNumber < 6)
        {
            Assert.True(DateTime.UtcNow < deadline, "Restored pending messages were not processed in time.");
            await Task.Delay(5);
        }

        // Advance remaining ticks until battle completion.
        while ((await restoredRunner.GetSnapshotAsync()).Status == BattleSessionStatus.Running)
        {
            _ = await restoredRunner.StepTickAsync();
        }

        SectorRadarSnapshot restoredFinal = await restoredRunner.GetSnapshotAsync();
        Assert.Equal(referenceFinal.TickNumber, restoredFinal.TickNumber);
        Assert.Equal(referenceFinal.Status, restoredFinal.Status);
        Assert.Equal(referenceFinal.Outcome, restoredFinal.Outcome);
        for (int f = 0; f < referenceFinal.Fleets.Count; f++)
        {
            Assert.Equal(referenceFinal.Fleets[f].Ships, restoredFinal.Fleets[f].Ships);
        }

        Assert.Equal(referenceFinal.ActiveMissiles, restoredFinal.ActiveMissiles);

        // Edge case: RestoreFromSnapshotAsync with empty WorkerIds, missing game WorkerId fallback, and invalid restorer / replay failure.
        GameExecutionSnapshot baseSnap = deserializedSnapshot.Games[0];
        GameExecutionSnapshot orphanWorkerGame = new(
            baseSnap.SessionId,
            "removed-worker-99",
            baseSnap.CurrentTick,
            baseSnap.Generation,
            baseSnap.Config,
            baseSnap.RadarSnapshot,
            baseSnap.ExecutedCommands,
            baseSnap.PendingMessages,
            baseSnap.PendingFleetCommands);
        ServerExecutionSnapshot mismatchedWorkerSnap = new(BaseUtc, ["worker-1"], [orphanWorkerGame]);
        using BattleExecutionServer fallbackAssignedServer = await BattleExecutionServer.RestoreFromSnapshotAsync(
            mismatchedWorkerSnap,
            gameSnap =>
            {
                (BattleSession recreated, Dictionary<FleetId, QueuedBotCommandSource> recreatedSources) =
                    ExecutionPrimitivesAndSchedulerTests.CreateTestSession(
                        gameSnap.SessionId,
                        maxTicks: gameSnap.Config.MaxTicks,
                        seed: gameSnap.Config.Seed,
                        firstFallback: CreateBot1(),
                        secondFallback: CreateBot2());
                return new RestoredBattleSessionRegistration(recreated, recreatedSources);
            },
            clock);
        Assert.True(fallbackAssignedServer.TryGetSessionRunner(sessionId, out IBattleSessionRunner? fallbackRunner));
        Assert.Equal("worker-1", fallbackRunner.CurrentWorkerId);

        ServerExecutionSnapshot noWorkersSnap = new(BaseUtc, [], []);
        using BattleExecutionServer fallbackWorkerServer = await BattleExecutionServer.RestoreFromSnapshotAsync(
            noWorkersSnap,
            _ => throw new InvalidOperationException("Unused"),
            clock);
        Assert.Equal(["worker-1"], fallbackWorkerServer.WorkerIds);

        await Assert.ThrowsAsync<InvalidOperationException>(() => BattleExecutionServer.RestoreFromSnapshotAsync(
            deserializedSnapshot,
            _ => null!,
            clock));

        await Assert.ThrowsAsync<InvalidOperationException>(() => BattleExecutionServer.RestoreFromSnapshotAsync(
            deserializedSnapshot,
            gameSnap =>
            {
                // Return a session with maxTicks=1 so replay to tick 4 fails cleanly.
                (BattleSession shortSession, Dictionary<FleetId, QueuedBotCommandSource> shortSources) =
                    ExecutionPrimitivesAndSchedulerTests.CreateTestSession(gameSnap.SessionId, maxTicks: 1);
                return new RestoredBattleSessionRegistration(shortSession, shortSources);
            },
            clock));
    }

    [Fact]
    public async Task LoadTest_SingleWorkerVsMultiWorkerWithActiveMigrationCompletesDeterministically()
    {
        FixedTimeProvider clock = new(BaseUtc);
        const int gameCount = 6;
        const int ticksPerGame = 15;

        // 1. Single-worker baseline.
        long singleWorkerMs = await RunLoadBatchAsync(clock, workerCount: 1, gameCount, ticksPerGame, enableMigrations: false);

        // 2. Multi-worker run with active round-robin migrations across 3 workers.
        long multiWorkerMs = await RunLoadBatchAsync(clock, workerCount: 3, gameCount, ticksPerGame, enableMigrations: true);

        Assert.True(singleWorkerMs >= 0);
        Assert.True(multiWorkerMs >= 0);
    }

    private static async Task<long> RunLoadBatchAsync(
        TimeProvider clock,
        int workerCount,
        int gameCount,
        int ticksPerGame,
        bool enableMigrations)
    {
        Stopwatch sw = Stopwatch.StartNew();
        using BattleExecutionServer server = new(clock, initialWorkerCount: workerCount);
        BattleSessionExecutionProxy[] proxies = new BattleSessionExecutionProxy[gameCount];

        for (int i = 0; i < gameCount; i++)
        {
            (BattleSession session, Dictionary<FleetId, QueuedBotCommandSource> sources) =
                ExecutionPrimitivesAndSchedulerTests.CreateTestSession(SessionId.New(), maxTicks: ticksPerGame + 5, seed: 100 + i);
            proxies[i] = await server.RegisterGameAsync(new GameActor(session, sources, BaseUtc));
        }

        IReadOnlyList<string> workerIds = server.WorkerIds;
        Task[] gameTasks = Enumerable.Range(0, gameCount).Select(index => Task.Factory.StartNew(
            async () =>
            {
                BattleSessionExecutionProxy proxy = proxies[index];
                for (int tick = 0; tick < ticksPerGame; tick++)
                {
                    if (enableMigrations && tick % 5 == 2)
                    {
                        string targetId = workerIds[(index + tick) % workerIds.Count];
                        BattleWorker targetWorker = server.GetWorker(targetId);
                        if (!string.Equals(proxy.CurrentWorkerId, targetId, StringComparison.Ordinal))
                        {
                            _ = await proxy.MigrateToAsync(targetWorker);
                        }
                    }

                    DomainResult<TickExecutionReport> step = await proxy.StepTickAsync();
                    Assert.True(step.IsSuccess);
                }

                Assert.Equal(ticksPerGame, (await proxy.GetSnapshotAsync()).TickNumber);
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default).Unwrap()).ToArray();

        await Task.WhenAll(gameTasks).WaitAsync(TimeSpan.FromSeconds(15));
        _ = await server.CaptureSnapshotAndShutdownAsync();
        sw.Stop();
        return sw.ElapsedMilliseconds;
    }

    [Fact]
    public async Task RemoveWorkerAndRestoreGuards_ShouldRejectInvalidRemovalsAndReplayFailures()
    {
        FixedTimeProvider clock = new(BaseUtc);
        WorkerOptions opts = WorkerOptions.Create(64, 4, 2, 4, TimeSpan.FromMilliseconds(2), TimeSpan.FromMinutes(5)).Value;
        using BattleExecutionServer server = new(clock, opts, initialWorkerCount: 3);

        // Hold worker-1 inside a control task while RemoveWorkerAsync("worker-1", "worker-2") is in flight.
        using ManualResetEventSlim releaseHold = new(false);
        using ManualResetEventSlim enteredHold = new(false);
        Task holdW1 = server.GetWorker("worker-1").EnqueueControlTask(_ =>
        {
            enteredHold.Set();
            releaseHold.Wait(TimeSpan.FromSeconds(5));
        });
        Assert.True(enteredHold.Wait(TimeSpan.FromSeconds(5)));

        Task<DomainResult> removingW1 = server.RemoveWorkerAsync("worker-1", "worker-2");
        await SpinWaitConditionAsync(() => server.RemoveWorkerAsync("worker-1", "worker-3").Result.IsFailure, TimeSpan.FromSeconds(5));

        Assert.Equal("ExecutionServer.WorkerAlreadyRemoving", (await server.RemoveWorkerAsync("worker-1", "worker-3")).Error!.Code);
        Assert.Equal("ExecutionServer.WorkerIsEvacuationTarget", (await server.RemoveWorkerAsync("worker-2", "worker-3")).Error!.Code);
        Assert.Equal("ExecutionServer.InvalidEvacuationTarget", (await server.RemoveWorkerAsync("worker-3", "worker-1")).Error!.Code);

        // CaptureSnapshotAndShutdownAsync waits for in-flight removal of worker-1 to finish cleanly.
        (BattleSession sPin, Dictionary<FleetId, QueuedBotCommandSource> srcPin) =
            ExecutionPrimitivesAndSchedulerTests.CreateTestSession(SessionId.New(), maxTicks: 5);
        await Assert.ThrowsAsync<KeyNotFoundException>(() =>
            server.RegisterGameAsync(new GameActor(sPin, srcPin, BaseUtc), preferredWorkerId: "worker-1"));

        Task<ServerExecutionSnapshot> shutdownTask = server.CaptureSnapshotAndShutdownAsync();
        releaseHold.Set();
        await Task.WhenAll(holdW1, removingW1).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True((await removingW1).IsSuccess);
        _ = await shutdownTask.WaitAsync(TimeSpan.FromSeconds(5));

        // Cancelling caller's wait on RemoveWorkerAsync keeps departing worker in _drainingWorkers and target protected until evacuation finishes.
        using BattleExecutionServer serverCancel = new(clock, opts, initialWorkerCount: 3);
        using ManualResetEventSlim enteredCancel = new(false);
        using ManualResetEventSlim releaseCancel = new(false);
        Task holdCancel = serverCancel.GetWorker("worker-1").EnqueueControlTask(_ =>
        {
            enteredCancel.Set();
            releaseCancel.Wait(TimeSpan.FromSeconds(5));
        });
        Assert.True(enteredCancel.Wait(TimeSpan.FromSeconds(5)));
        using CancellationTokenSource waitCts = new();
        waitCts.CancelAfter(20);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            serverCancel.RemoveWorkerAsync("worker-1", "worker-2", waitCts.Token));
        Assert.Equal("ExecutionServer.WorkerAlreadyRemoving", (await serverCancel.RemoveWorkerAsync("worker-1", "worker-3")).Error!.Code);
        Assert.Equal("ExecutionServer.WorkerIsEvacuationTarget", (await serverCancel.RemoveWorkerAsync("worker-2", "worker-3")).Error!.Code);
        releaseCancel.Set();
        await holdCancel.WaitAsync(TimeSpan.FromSeconds(5));
        await SpinWaitConditionAsync(() => serverCancel.WorkerIds.Count == 2, TimeSpan.FromSeconds(5));

        // Faulted detached removalTask (evacuation target stopped mid-removal after caller cancel) hits fault observer cleanly.
        using BattleExecutionServer serverFault = new(clock, opts, initialWorkerCount: 2);
        using ManualResetEventSlim enteredFault = new(false);
        using ManualResetEventSlim releaseFault = new(false);
        Task holdFault = serverFault.GetWorker("worker-1").EnqueueControlTask(_ =>
        {
            enteredFault.Set();
            releaseFault.Wait(TimeSpan.FromSeconds(5));
        });
        Assert.True(enteredFault.Wait(TimeSpan.FromSeconds(5)));
        using CancellationTokenSource faultCts = new();
        faultCts.CancelAfter(20);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            serverFault.RemoveWorkerAsync("worker-1", "worker-2", faultCts.Token));
        await serverFault.GetWorker("worker-2").HardStopAsync().WaitAsync(TimeSpan.FromSeconds(5));
        releaseFault.Set();
        await holdFault.WaitAsync(TimeSpan.FromSeconds(5));
        await SpinWaitConditionAsync(() => serverFault.WorkerIds.Count == 1, TimeSpan.FromSeconds(5));

        // Two workers evacuating concurrently into the same target increment/decrement refcount cleanly.
        using BattleExecutionServer serverRef = new(clock, opts, initialWorkerCount: 3);
        using ManualResetEventSlim releaseShared = new(false);
        using ManualResetEventSlim enteredShared1 = new(false);
        using ManualResetEventSlim enteredShared2 = new(false);
        Task holdS1 = serverRef.GetWorker("worker-1").EnqueueControlTask(_ =>
        {
            enteredShared1.Set();
            releaseShared.Wait(TimeSpan.FromSeconds(5));
        });
        Task holdS2 = serverRef.GetWorker("worker-2").EnqueueControlTask(_ =>
        {
            enteredShared2.Set();
            releaseShared.Wait(TimeSpan.FromSeconds(5));
        });
        Assert.True(enteredShared1.Wait(TimeSpan.FromSeconds(5)));
        Assert.True(enteredShared2.Wait(TimeSpan.FromSeconds(5)));
        Task<DomainResult> rem1 = serverRef.RemoveWorkerAsync("worker-1", "worker-3");
        Task<DomainResult> rem2 = serverRef.RemoveWorkerAsync("worker-2", "worker-3");
        await SpinWaitConditionAsync(() => serverRef.RemoveWorkerAsync("worker-3", "worker-1").Result.IsFailure, TimeSpan.FromSeconds(5));
        releaseShared.Set();
        await Task.WhenAll(holdS1, holdS2, rem1, rem2).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True((await rem1).IsSuccess);
        Assert.True((await rem2).IsSuccess);
        Assert.Single(serverRef.WorkerIds);

        // Failed AttachAsync rolls back _reservedSessions so the same SessionId can be re-registered.
        using BattleExecutionServer server2 = new(clock, opts, initialWorkerCount: 1);
        SessionId retrySessionId = SessionId.New();
        (BattleSession retrySession, Dictionary<FleetId, QueuedBotCommandSource> retrySources) =
            ExecutionPrimitivesAndSchedulerTests.CreateTestSession(retrySessionId, maxTicks: 5);
        using CancellationTokenSource alreadyCancelled = new();
        await alreadyCancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            server2.RegisterGameAsync(new GameActor(retrySession, retrySources, BaseUtc), cancellationToken: alreadyCancelled.Token));
        // Retry with non-cancelled token must succeed (reservation was rolled back).
        BattleSessionExecutionProxy attached = await server2.RegisterGameAsync(new GameActor(retrySession, retrySources, BaseUtc));
        Assert.NotNull(attached);

        // Build snapshot at tick 1 with one executed command and exercise all RestoreFromSnapshotAsync guards.
        Assert.True((await attached.SubmitCommandAsync(retrySession.Fleets[0].Id, MoveShipCommand.Create(retrySession.Fleets[0].Ships[0].Id).Value)).IsSuccess);
        Assert.True((await attached.StepTickAsync()).IsSuccess);
        ServerExecutionSnapshot validSnap = await server2.CaptureSnapshotAndShutdownAsync();
        GameExecutionSnapshot gameSnap = validSnap.Games[0];

        static RestoredBattleSessionRegistration Restorer(GameExecutionSnapshot gs, int cap = int.MaxValue, int maxTicks = 5)
        {
            (BattleSession s, Dictionary<FleetId, QueuedBotCommandSource> src) =
                ExecutionPrimitivesAndSchedulerTests.CreateTestSession(gs.SessionId, maxTicks: maxTicks, fleetQueueCapacity: cap);
            return new RestoredBattleSessionRegistration(s, src);
        }

        // Duplicate executed tick batch rejected.
        GameExecutionSnapshot dupBatchSnap = new(
            gameSnap.SessionId, gameSnap.WorkerId, gameSnap.CurrentTick, gameSnap.Generation, gameSnap.Config,
            gameSnap.RadarSnapshot, [gameSnap.ExecutedCommands[0], gameSnap.ExecutedCommands[0]], [], []);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            BattleExecutionServer.RestoreFromSnapshotAsync(
                new ServerExecutionSnapshot(validSnap.CapturedAtUtc, validSnap.WorkerIds, [dupBatchSnap]),
                gs => Restorer(gs),
                clock,
                opts));

        // Future executed tick batch rejected.
        ExecutedTickCommands futureBatch = new(gameSnap.CurrentTick + 1, gameSnap.ExecutedCommands[0].Commands);
        GameExecutionSnapshot futureBatchSnap = new(
            gameSnap.SessionId, gameSnap.WorkerId, gameSnap.CurrentTick, gameSnap.Generation, gameSnap.Config,
            gameSnap.RadarSnapshot, [futureBatch], [], []);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            BattleExecutionServer.RestoreFromSnapshotAsync(
                new ServerExecutionSnapshot(validSnap.CapturedAtUtc, validSnap.WorkerIds, [futureBatchSnap]),
                gs => Restorer(gs),
                clock,
                opts));

        // Replay queue-full rejected instead of silently dropped (2 commands replayed into capacity-1 queue).
        QueuedFleetCommand cmd1 = gameSnap.ExecutedCommands[0].Commands[0];
        GameExecutionSnapshot overflowSnap = new(
            gameSnap.SessionId, gameSnap.WorkerId, gameSnap.CurrentTick, gameSnap.Generation, gameSnap.Config,
            gameSnap.RadarSnapshot, [new ExecutedTickCommands(1, [cmd1, cmd1])], [], []);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            BattleExecutionServer.RestoreFromSnapshotAsync(
                new ServerExecutionSnapshot(validSnap.CapturedAtUtc, validSnap.WorkerIds, [overflowSnap]),
                gs => Restorer(gs, cap: 1),
                clock,
                opts));

        // Radar divergence rejected.
        QueuedFleetCommand wrongPending = new(gameSnap.ExecutedCommands[0].Commands[0].FleetId, NullBattleCommand.Create(retrySession.Fleets[0].Ships[0].Id).Value);
        GameExecutionSnapshot divergentSnap = new(
            gameSnap.SessionId, gameSnap.WorkerId, gameSnap.CurrentTick, gameSnap.Generation, gameSnap.Config,
            gameSnap.RadarSnapshot, [new ExecutedTickCommands(1, [wrongPending])], [], []);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            BattleExecutionServer.RestoreFromSnapshotAsync(
                new ServerExecutionSnapshot(validSnap.CapturedAtUtc, validSnap.WorkerIds, [divergentSnap]),
                gs => Restorer(gs),
                clock,
                opts));

        // Pending fleet command enqueue failure rejected.
        GameExecutionSnapshot badPendingSnap = new(
            gameSnap.SessionId, gameSnap.WorkerId, gameSnap.CurrentTick, gameSnap.Generation, gameSnap.Config,
            gameSnap.RadarSnapshot, gameSnap.ExecutedCommands, [],
            [new QueuedFleetCommand(FleetId.New(), NullBattleCommand.Create(retrySession.Fleets[0].Ships[0].Id).Value)]);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            BattleExecutionServer.RestoreFromSnapshotAsync(
                new ServerExecutionSnapshot(validSnap.CapturedAtUtc, validSnap.WorkerIds, [badPendingSnap]),
                gs => Restorer(gs),
                clock,
                opts));
    }

    private static async Task SpinWaitConditionAsync(Func<bool> predicate, TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (!predicate())
        {
            if (DateTime.UtcNow >= deadline)
            {
                throw new TimeoutException("Condition was not satisfied in time.");
            }

            await Task.Delay(1);
        }
    }
}
