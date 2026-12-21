using System.Text.Json;
using System.Text.Json.Serialization;

using SpaceBattle.BattleCore.Abstractions;
using SpaceBattle.BattleCore.Catalogs;
using SpaceBattle.BattleCore.Commands;
using SpaceBattle.BattleCore.Execution;
using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.BattleCore.Session;
using SpaceBattle.BattleCore.Tests.EndToEnd;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Tests.Execution;

public sealed class ExecutionPrimitivesAndSchedulerTests
{
    private static readonly DateTimeOffset BaseUtc = new(2026, 12, 17, 20, 0, 0, TimeSpan.Zero);

    private static readonly JsonSerializerOptions IgnoreDefaultJsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
    };

    [Fact]
    public async Task Mailboxes_EnforceCapacityFifoDrainWaitingAndCompletion()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SingleThreadMailbox<string>(0));
        SingleThreadMailbox<string> single = new(capacity: 2);
        Assert.Equal(2, single.Capacity);
        Assert.Empty(single.DrainAll());
        Assert.Throws<ArgumentNullException>(() => single.TryEnqueue(null!));

        Assert.True(single.TryEnqueue("a"));
        Assert.True(single.TryEnqueue("b"));
        Assert.False(single.TryEnqueue("c"));
        Assert.Equal(2, single.Count);
        Assert.Equal(["a", "b"], single.Snapshot());
        Assert.True(single.TryDequeue(out string? first));
        Assert.Equal("a", first);
        Assert.Equal(["b"], single.DrainAll());
        Assert.False(single.TryDequeue(out _));

        Assert.Throws<ArgumentOutOfRangeException>(() => new WorkerMailbox<string>(0));
        WorkerMailbox<string> workerMailbox = new(capacity: 2);
        Assert.Equal(2, workerMailbox.Capacity);
        Assert.False(workerMailbox.IsAddingCompleted);
        Assert.Empty(workerMailbox.DrainAll());
        Assert.Throws<ArgumentNullException>(() => workerMailbox.TryEnqueue(null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => workerMailbox.TryDequeueWaiting(TimeSpan.FromMilliseconds(-1), out _));

        // Empty wait times out cleanly.
        Assert.False(workerMailbox.TryDequeueWaiting(TimeSpan.FromMilliseconds(5), out _));

        Assert.True(workerMailbox.TryEnqueue("x"));
        Assert.True(workerMailbox.TryEnqueue("y"));
        Assert.False(workerMailbox.TryEnqueue("z"));
        Assert.Equal(2, workerMailbox.Count);

        Assert.True(workerMailbox.TryDequeueWaiting(TimeSpan.FromMilliseconds(5), out string? x));
        Assert.Equal("x", x);
        Assert.Equal(["y"], workerMailbox.DrainAll());

        // Producer wakes a waiting consumer cleanly.
        Task producer = Task.Factory.StartNew(
            () =>
            {
                Thread.Sleep(15);
                Assert.True(workerMailbox.TryEnqueue("woke"));
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
        Assert.True(workerMailbox.TryDequeueWaiting(TimeSpan.FromSeconds(2), out string? woke));
        Assert.Equal("woke", woke);
        await producer.WaitAsync(TimeSpan.FromSeconds(2));

        workerMailbox.CompleteAdding();
        Assert.True(workerMailbox.IsAddingCompleted);
        Assert.False(workerMailbox.TryEnqueue("after-complete"));
        Assert.False(workerMailbox.TryDequeueWaiting(TimeSpan.FromMilliseconds(5), out _));
    }

    [Fact]
    public void EventsMessagesSnapshotsAndOptions_ValidateInvariantsAndRoundTripJson()
    {
        SessionId sessionId = SessionId.New();
        FleetId fleetId = FleetId.New();
        ShipId shipId = ShipId.New();
        DateTimeOffset offsetUtc = new(2026, 12, 17, 23, 0, 0, TimeSpan.FromHours(3));

        // BattleSessionMigratedEvent
        BattleSessionMigratedEvent migrated = new(Guid.NewGuid(), offsetUtc, sessionId, " worker-1 ", " worker-2 ", 10, 20, atTick: 0, generation: 1);
        Assert.Equal("worker-1", migrated.FromWorkerId);
        Assert.Equal("worker-2", migrated.ToWorkerId);
        Assert.Equal(TimeSpan.Zero, migrated.OccurredAtUtc.Offset);
        BattleSessionMigratedEvent restoredMigrated = JsonSerializer.Deserialize<BattleSessionMigratedEvent>(
            JsonSerializer.Serialize(migrated, IgnoreDefaultJsonOptions),
            IgnoreDefaultJsonOptions)!;
        Assert.Equal(migrated, restoredMigrated);

        Assert.Throws<ArgumentException>(() => new BattleSessionMigratedEvent(Guid.Empty, BaseUtc, sessionId, "w1", "w2", 1, 2, 0, 1));
        Assert.Throws<ArgumentException>(() => new BattleSessionMigratedEvent(Guid.NewGuid(), default, sessionId, "w1", "w2", 1, 2, 0, 1));
        Assert.Throws<ArgumentException>(() => new BattleSessionMigratedEvent(Guid.NewGuid(), BaseUtc, default, "w1", "w2", 1, 2, 0, 1));
        Assert.Throws<ArgumentException>(() => new BattleSessionMigratedEvent(Guid.NewGuid(), BaseUtc, sessionId, " ", "w2", 1, 2, 0, 1));
        Assert.Throws<ArgumentException>(() => new BattleSessionMigratedEvent(Guid.NewGuid(), BaseUtc, sessionId, "w1", " ", 1, 2, 0, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BattleSessionMigratedEvent(Guid.NewGuid(), BaseUtc, sessionId, "w1", "w2", 0, 2, 0, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BattleSessionMigratedEvent(Guid.NewGuid(), BaseUtc, sessionId, "w1", "w2", 1, 0, 0, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BattleSessionMigratedEvent(Guid.NewGuid(), BaseUtc, sessionId, "w1", "w2", 1, 2, -1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BattleSessionMigratedEvent(Guid.NewGuid(), BaseUtc, sessionId, "w1", "w2", 1, 2, 0, 0));

        // QueuedFleetCommand & polymorphic GameActorMessage
        IBattleCommand moveCmd = new MoveShipCommand(shipId);
        QueuedFleetCommand queuedCmd = new(fleetId, moveCmd);
        Assert.Throws<ArgumentException>(() => new QueuedFleetCommand(default, moveCmd));
        Assert.Throws<ArgumentNullException>(() => new QueuedFleetCommand(fleetId, null!));

        GameActorMessage submitMsg = new SubmitFleetCommandMessage(fleetId, moveCmd);
        GameActorMessage advanceMsg = new AdvanceTickMessage(3);
        Assert.Equal(SubmitFleetCommandMessage.CanonicalType, submitMsg.MessageType);
        Assert.Equal(AdvanceTickMessage.CanonicalType, advanceMsg.MessageType);
        Assert.Throws<ArgumentException>(() => new SubmitFleetCommandMessage(default, moveCmd));
        Assert.Throws<ArgumentNullException>(() => new SubmitFleetCommandMessage(fleetId, null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AdvanceTickMessage(0));

        GameActorMessage[] restoredMessages = JsonSerializer.Deserialize<GameActorMessage[]>(
            JsonSerializer.Serialize(new[] { submitMsg, advanceMsg }, IgnoreDefaultJsonOptions),
            IgnoreDefaultJsonOptions)!;
        Assert.Equal(2, restoredMessages.Length);
        SubmitFleetCommandMessage restoredSubmit = Assert.IsType<SubmitFleetCommandMessage>(restoredMessages[0]);
        Assert.Equal(fleetId, restoredSubmit.FleetId);
        Assert.Equal(moveCmd, restoredSubmit.Command);
        AdvanceTickMessage restoredAdvance = Assert.IsType<AdvanceTickMessage>(restoredMessages[1]);
        Assert.Equal(3, restoredAdvance.TickCount);

        // Non-serializable IBattleCommand (directly or nested inside MacroBattleCommand) is rejected before entering queues.
        IBattleCommand unregisteredCmd = new NonSerializableTestCommand(shipId);
        IBattleCommand macroWithUnregistered = MacroBattleCommand.Create(shipId, [moveCmd, unregisteredCmd]).Value;
        Assert.Throws<ArgumentException>(() => new QueuedFleetCommand(fleetId, unregisteredCmd));
        Assert.Throws<ArgumentException>(() => new QueuedFleetCommand(fleetId, macroWithUnregistered));
        Assert.Throws<ArgumentException>(() => new SubmitFleetCommandMessage(fleetId, unregisteredCmd));
        Assert.Throws<ArgumentException>(() => new SubmitFleetCommandMessage(fleetId, macroWithUnregistered));
        Assert.Throws<ArgumentNullException>(() => BattleCommandSerialization.ValidateSerializable(null!));

        (BattleSession serialSession, Dictionary<FleetId, QueuedBotCommandSource> serialSources) = CreateTestSession(SessionId.New());
        GameActor serialActor = new(serialSession, serialSources, BaseUtc);
        FleetId serialFleetId = serialSession.Fleets[0].Id;
        ShipId serialShipId = serialSession.Fleets[0].Ships[0].Id;
        DomainResult rejectedDirect = serialActor.EnqueueFleetCommand(serialFleetId, unregisteredCmd);
        DomainResult rejectedMacro = serialActor.EnqueueFleetCommand(serialFleetId, macroWithUnregistered);
        Assert.True(rejectedDirect.IsFailure);
        Assert.Equal("Command.NonSerializableType", rejectedDirect.Error.Code);
        Assert.True(rejectedMacro.IsFailure);
        Assert.Equal("Command.NonSerializableType", rejectedMacro.Error.Code);
        Assert.Equal(0, serialSources[serialFleetId].PendingCommandCount);
        Assert.Empty(serialActor.CaptureSnapshot("worker-1").PendingFleetCommands);

        // Supported serializable commands round-trip through JSON and execute equivalently.
        IBattleCommand supportedMacro = MacroBattleCommand.Create(
            serialShipId,
            [
                MoveShipCommand.Create(serialShipId).Value,
                RotateShipCommand.Create(serialShipId, RotationDirection.CounterClockwise, 1).Value,
                NullBattleCommand.Create(serialShipId).Value,
            ]).Value;
        QueuedFleetCommand supportedQueued = new(serialFleetId, supportedMacro);
        QueuedFleetCommand restoredQueued = JsonSerializer.Deserialize<QueuedFleetCommand>(
            JsonSerializer.Serialize(supportedQueued, IgnoreDefaultJsonOptions),
            IgnoreDefaultJsonOptions)!;
        Assert.Equal(supportedQueued, restoredQueued);

        (BattleSession replaySession, Dictionary<FleetId, QueuedBotCommandSource> replaySources) = CreateTestSession(serialSession.Id);
        GameActor replayActor = new(replaySession, replaySources, BaseUtc);
        Assert.True(serialActor.EnqueueFleetCommand(serialFleetId, supportedMacro).IsSuccess);
        Assert.True(replayActor.EnqueueFleetCommand(restoredQueued.FleetId, restoredQueued.Command).IsSuccess);
        TickExecutionReport originalReport = serialActor.StepSingleTick().Value;
        TickExecutionReport restoredReport = replayActor.StepSingleTick().Value;
        Assert.Equal(
            originalReport.RadarSnapshot.Fleets[0].Ships[0].Position,
            restoredReport.RadarSnapshot.Fleets[0].Ships[0].Position);
        Assert.Equal(
            originalReport.RadarSnapshot.Fleets[0].Ships[0].Heading,
            restoredReport.RadarSnapshot.Fleets[0].Ships[0].Heading);

        // QueuedBotCommandSource
        QueuedBotCommandSource bareSource = new(fallbackSource: null, queueCapacity: 1);
        Assert.Throws<ArgumentNullException>(() => bareSource.TryEnqueueCommand(null!));
        Assert.Throws<ArgumentNullException>(() => bareSource.GetCommands(null!));
        BotDecisionContext decisionCtx = new(fleetId, 1, SectorBounds.CreateFromSize(100, 100).Value, [], [], []);
        Assert.Empty(bareSource.GetCommands(decisionCtx));
        Assert.True(bareSource.TryEnqueueCommand(moveCmd));
        Assert.False(bareSource.TryEnqueueCommand(moveCmd));
        Assert.Equal(1, bareSource.PendingCommandCount);
        Assert.Single(bareSource.CapturePendingCommands());
        Assert.Single(bareSource.GetCommands(decisionCtx));
        Assert.Equal(0, bareSource.PendingCommandCount);

        QueuedBotCommandSource withFallback = new(new ScriptedBotCommandSource(_ => [moveCmd]));
        Assert.Single(withFallback.GetCommands(decisionCtx));

        // ExecutedTickCommands, GameExecutionSnapshot, ServerExecutionSnapshot
        Assert.Throws<ArgumentOutOfRangeException>(() => new ExecutedTickCommands(0, [queuedCmd]));
        Assert.Throws<ArgumentNullException>(() => new ExecutedTickCommands(1, null!));
        Assert.Throws<ArgumentException>(() => new ExecutedTickCommands(1, [null!]));

        (BattleSession session, Dictionary<FleetId, QueuedBotCommandSource> sources) = CreateTestSession(sessionId);
        GameActor actor = new(session, sources, BaseUtc);
        GameExecutionSnapshot gameSnapshot = actor.CaptureSnapshot("worker-1");
        ExecutedTickCommands executedBatch = new(1, [queuedCmd]);
        GameExecutionSnapshot fullGameSnapshot = new(
            sessionId,
            " worker-1 ",
            0,
            0,
            session.Config,
            session.CaptureRadarSnapshot(),
            [executedBatch],
            [submitMsg, advanceMsg],
            [queuedCmd]);

        Assert.Throws<ArgumentException>(() => new GameExecutionSnapshot(default, "w1", 0, 0, session.Config, gameSnapshot.RadarSnapshot, [], [], []));
        Assert.Throws<ArgumentException>(() => new GameExecutionSnapshot(sessionId, " ", 0, 0, session.Config, gameSnapshot.RadarSnapshot, [], [], []));
        Assert.Throws<ArgumentOutOfRangeException>(() => new GameExecutionSnapshot(sessionId, "w1", -1, 0, session.Config, gameSnapshot.RadarSnapshot, [], [], []));
        Assert.Throws<ArgumentOutOfRangeException>(() => new GameExecutionSnapshot(sessionId, "w1", 0, -1, session.Config, gameSnapshot.RadarSnapshot, [], [], []));
        Assert.Throws<ArgumentNullException>(() => new GameExecutionSnapshot(sessionId, "w1", 0, 0, null!, gameSnapshot.RadarSnapshot, [], [], []));
        Assert.Throws<ArgumentNullException>(() => new GameExecutionSnapshot(sessionId, "w1", 0, 0, session.Config, null!, [], [], []));
        Assert.Throws<ArgumentException>(() => new GameExecutionSnapshot(SessionId.New(), "w1", 0, 0, session.Config, gameSnapshot.RadarSnapshot, [], [], []));
        BattleSession otherSession = CreateTestSession(SessionId.New()).Session;
        Assert.Throws<ArgumentException>(() => new GameExecutionSnapshot(sessionId, "w1", 0, 0, session.Config, otherSession.CaptureRadarSnapshot(), [], [], []));
        Assert.Throws<ArgumentException>(() => new GameExecutionSnapshot(sessionId, "w1", 1, 0, session.Config, gameSnapshot.RadarSnapshot, [], [], []));
        Assert.Throws<ArgumentNullException>(() => new GameExecutionSnapshot(sessionId, "w1", 0, 0, session.Config, gameSnapshot.RadarSnapshot, null!, [], []));
        Assert.Throws<ArgumentException>(() => new GameExecutionSnapshot(sessionId, "w1", 0, 0, session.Config, gameSnapshot.RadarSnapshot, [null!], [], []));

        ServerExecutionSnapshot serverSnapshot = new(offsetUtc, ["worker-2", "worker-1"], [fullGameSnapshot]);
        Assert.Equal(["worker-1", "worker-2"], serverSnapshot.WorkerIds);
        Assert.Equal(TimeSpan.Zero, serverSnapshot.CapturedAtUtc.Offset);

        string serverJson = JsonSerializer.Serialize(serverSnapshot, IgnoreDefaultJsonOptions);
        ServerExecutionSnapshot restoredServer = JsonSerializer.Deserialize<ServerExecutionSnapshot>(serverJson, IgnoreDefaultJsonOptions)!;
        Assert.Equal(serverSnapshot.WorkerIds, restoredServer.WorkerIds);
        Assert.Single(restoredServer.Games);
        Assert.Equal(2, restoredServer.Games[0].PendingMessages.Count);
        Assert.Single(restoredServer.Games[0].PendingFleetCommands);

        Assert.Throws<ArgumentException>(() => new ServerExecutionSnapshot(default, ["w1"], []));
        Assert.Throws<ArgumentNullException>(() => new ServerExecutionSnapshot(BaseUtc, null!, []));
        Assert.Throws<ArgumentNullException>(() => new ServerExecutionSnapshot(BaseUtc, ["w1"], null!));
        Assert.Throws<ArgumentException>(() => new ServerExecutionSnapshot(BaseUtc, [" "], []));
        Assert.Throws<ArgumentException>(() => new ServerExecutionSnapshot(BaseUtc, ["w1", "w1"], []));
        Assert.Throws<ArgumentException>(() => new ServerExecutionSnapshot(BaseUtc, ["w1"], [null!]));
        Assert.Throws<ArgumentException>(() => new ServerExecutionSnapshot(BaseUtc, ["w1"], [fullGameSnapshot, fullGameSnapshot]));

        // WorkerOptions
        Assert.Equal(WorkerOptions.DefaultInputQueueCapacity, WorkerOptions.Default.InputQueueCapacity);
        Assert.Equal("WorkerOptions.InvalidInputQueueCapacity", WorkerOptions.Create(0, 4, 4, 4, TimeSpan.FromMilliseconds(1), TimeSpan.FromMinutes(1)).Error!.Code);
        Assert.Equal("WorkerOptions.InvalidMaxInputBatchSize", WorkerOptions.Create(4, 0, 4, 4, TimeSpan.FromMilliseconds(1), TimeSpan.FromMinutes(1)).Error!.Code);
        Assert.Equal("WorkerOptions.InvalidMaxMessagesPerGameQuantum", WorkerOptions.Create(4, 4, 0, 4, TimeSpan.FromMilliseconds(1), TimeSpan.FromMinutes(1)).Error!.Code);
        Assert.Equal("WorkerOptions.InvalidMaxForwardingHops", WorkerOptions.Create(4, 4, 4, 0, TimeSpan.FromMilliseconds(1), TimeSpan.FromMinutes(1)).Error!.Code);
        Assert.Equal("WorkerOptions.InvalidIdleWaitTimeout", WorkerOptions.Create(4, 4, 4, 4, TimeSpan.Zero, TimeSpan.FromMinutes(1)).Error!.Code);
        Assert.Equal("WorkerOptions.InvalidOrphanIdleTimeout", WorkerOptions.Create(4, 4, 4, 4, TimeSpan.FromMilliseconds(1), TimeSpan.Zero).Error!.Code);
        Assert.True(WorkerOptions.Create(16, 4, 2, 4, TimeSpan.FromMilliseconds(2), TimeSpan.FromSeconds(30)).IsSuccess);
    }

    [Fact]
    public void GameActorAndWorkerScheduler_EnforceQuantaActiveWaitingSeparationAndOrphanEviction()
    {
        SessionId s1 = SessionId.Parse("00000000-0000-0000-0000-000000000001");
        SessionId s2 = SessionId.Parse("00000000-0000-0000-0000-000000000002");
        (BattleSession session1, Dictionary<FleetId, QueuedBotCommandSource> sources1) = CreateTestSession(s1, maxTicks: 2, fleetQueueCapacity: 1);
        (BattleSession session2, Dictionary<FleetId, QueuedBotCommandSource> sources2) = CreateTestSession(s2, maxTicks: 10);

        Assert.Throws<ArgumentNullException>(() => new GameActor(null!, sources1, BaseUtc));
        Assert.Throws<ArgumentNullException>(() => new GameActor(session1, null!, BaseUtc));
        Assert.Throws<ArgumentException>(() => new GameActor(session1, sources1, default));
        Assert.Throws<ArgumentException>(() => new GameActor(session1, new Dictionary<FleetId, QueuedBotCommandSource> { [default] = new() }, BaseUtc));
        Assert.Throws<ArgumentException>(() => new GameActor(session1, new Dictionary<FleetId, QueuedBotCommandSource> { [FleetId.New()] = null! }, BaseUtc));

        GameActor actor1 = new(session1, sources1, BaseUtc);
        GameActor actor2 = new(session2, sources2, BaseUtc);
        FleetId fleet1 = session1.Fleets[0].Id;
        ShipId ship1 = session1.Fleets[0].Ships[0].Id;

        Assert.Equal("GameActor.EmptyFleetId", actor1.EnqueueFleetCommand(default, new MoveShipCommand(ship1)).Error!.Code);
        Assert.Equal("GameActor.NullCommand", actor1.EnqueueFleetCommand(fleet1, null!).Error!.Code);
        Assert.Equal("GameActor.UnknownFleet", actor1.EnqueueFleetCommand(FleetId.New(), new MoveShipCommand(ship1)).Error!.Code);
        Assert.True(actor1.EnqueueFleetCommand(fleet1, new MoveShipCommand(ship1)).IsSuccess);
        Assert.Equal("GameActor.FleetCommandQueueFull", actor1.EnqueueFleetCommand(fleet1, new MoveShipCommand(ship1)).Error!.Code);

        Assert.Throws<ArgumentOutOfRangeException>(() => actor1.ProcessMessageQuantum(0, BaseUtc));
        Assert.Equal(0, actor1.ProcessMessageQuantum(2, BaseUtc));
        Assert.Empty(actor1.DrainMigrationEvents());
        Assert.Throws<ArgumentNullException>(() => actor1.RecordMigrationEvent(null!));
        Assert.Throws<ArgumentException>(() => actor1.CaptureSnapshot(" "));

        // AdvanceTickMessage stops early once BattleSession completes (maxTicks=2, asked for 5).
        Assert.True(actor1.MessageWriter.TryEnqueue(new AdvanceTickMessage(5)));
        Assert.Equal(1, actor1.ProcessMessageQuantum(4, BaseUtc.AddSeconds(1)));
        Assert.Equal(2, actor1.Session.CurrentTick);
        Assert.Equal(BattleSessionStatus.Completed, actor1.Session.Status);
        Assert.True(actor1.LastExecutedThreadId > 0);
        Assert.Equal(0, actor1.MessageReader.Count);

        // WorkerScheduler tests.
        Assert.Throws<ArgumentOutOfRangeException>(() => new WorkerScheduler(0, TimeSpan.FromMinutes(1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new WorkerScheduler(2, TimeSpan.Zero));

        WorkerScheduler scheduler = new(maxMessagesPerQuantum: 1, orphanIdleTimeout: TimeSpan.FromSeconds(30));
        Assert.Equal(1, scheduler.MaxMessagesPerQuantum);
        Assert.Equal(TimeSpan.FromSeconds(30), scheduler.OrphanIdleTimeout);
        Assert.Throws<ArgumentNullException>(() => scheduler.RegisterGame(null!));
        Assert.Throws<ArgumentNullException>(() => scheduler.NotifyMessageEnqueued(null!));
        Assert.Empty(scheduler.SweepOrphanedGames(BaseUtc));
        Assert.False(scheduler.RunOneQuantum(BaseUtc));

        // Register actor2 with 2 messages -> immediately active; register actor1 idle -> waiting.
        FleetId fleet2 = session2.Fleets[0].Id;
        ShipId ship2 = session2.Fleets[0].Ships[0].Id;
        Assert.True(actor2.MessageWriter.TryEnqueue(new SubmitFleetCommandMessage(fleet2, new MoveShipCommand(ship2))));
        Assert.True(actor2.MessageWriter.TryEnqueue(new AdvanceTickMessage(1)));

        scheduler.RegisterGame(actor2);
        scheduler.RegisterGame(actor1);
        Assert.Throws<InvalidOperationException>(() => scheduler.RegisterGame(actor1));
        Assert.Equal(2, scheduler.TotalGameCount);
        Assert.Equal(1, scheduler.ActiveGameCount);
        Assert.Equal(1, scheduler.WaitingGameCount);
        Assert.Equal([s1, s2], scheduler.GetAllGamesOrdered().Select(static a => a.SessionId).ToArray());

        // NotifyMessageEnqueued on unregistered actor is a safe no-op.
        GameActor unregistered = new(CreateTestSession(SessionId.New()).Session, new Dictionary<FleetId, QueuedBotCommandSource>(), BaseUtc);
        scheduler.NotifyMessageEnqueued(unregistered);

        // Quantum budget = 1 -> first quantum runs SubmitFleetCommandMessage, actor2 stays active.
        Assert.True(scheduler.RunOneQuantum(BaseUtc.AddSeconds(5)));
        Assert.Equal(1, scheduler.ActiveGameCount);

        // Second quantum runs AdvanceTickMessage, actor2 moves to waiting.
        Assert.True(scheduler.RunOneQuantum(BaseUtc.AddSeconds(6)));
        Assert.Equal(0, scheduler.ActiveGameCount);
        Assert.Equal(2, scheduler.WaitingGameCount);
        Assert.Equal(1, actor2.Session.CurrentTick);

        // Notify moves waiting actor2 back to active, then remove it lazily while active.
        Assert.True(actor2.MessageWriter.TryEnqueue(new AdvanceTickMessage(1)));
        scheduler.NotifyMessageEnqueued(actor2);
        scheduler.NotifyMessageEnqueued(actor2); // Already active -> no duplicate enqueue.
        Assert.True(scheduler.TryRemoveGame(s2, out GameActor? removed));
        Assert.Same(actor2, removed);
        Assert.False(scheduler.TryRemoveGame(s2, out _));
        Assert.False(scheduler.RunOneQuantum(BaseUtc.AddSeconds(7))); // Skips lazily removed actor2.

        // Orphan sweep: not expired at +10s, evicted at +40s.
        Assert.Empty(scheduler.SweepOrphanedGames(BaseUtc.AddSeconds(10)));
        IReadOnlyList<SessionId> evicted = scheduler.SweepOrphanedGames(BaseUtc.AddSeconds(40));
        Assert.Equal([s1], evicted);
        Assert.True(actor1.IsClosed);
        Assert.Equal("GameActor.Closed", actor1.EnqueueFleetCommand(fleet1, new MoveShipCommand(ship1)).Error!.Code);
        Assert.Equal("GameActor.Closed", actor1.StepSingleTick().Error!.Code);
        Assert.Equal(0, scheduler.TotalGameCount);
    }

    [Fact]
    public void GameActor_And_SubmitFleetCommandMessage_ShouldEnforceStepGenerationNumbers()
    {
        SessionId sessionId = SessionId.New();
        (BattleSession session, Dictionary<FleetId, QueuedBotCommandSource> sources) = CreateTestSession(sessionId);
        FleetId fleet1 = session.Fleets[0].Id;
        ShipId ship1 = session.Fleets[0].Ships[0].Id;
        IBattleCommand move = MoveShipCommand.Create(ship1).Value;

        Assert.Throws<ArgumentOutOfRangeException>(() => new SubmitFleetCommandMessage(fleet1, move, expectedTickGeneration: -1));

        // JSON round-trip with explicit ExpectedTickGeneration and default null
        SubmitFleetCommandMessage withGen = new(fleet1, move, expectedTickGeneration: 5);
        Assert.Equal(5, withGen.ExpectedTickGeneration);
        GameActorMessage? restoredWithGen = JsonSerializer.Deserialize<GameActorMessage>(
            JsonSerializer.Serialize<GameActorMessage>(withGen));
        SubmitFleetCommandMessage typedWithGen = Assert.IsType<SubmitFleetCommandMessage>(restoredWithGen);
        Assert.Equal(5, typedWithGen.ExpectedTickGeneration);

        SubmitFleetCommandMessage noGen = new(fleet1, move);
        Assert.Null(noGen.ExpectedTickGeneration);
        GameActorMessage? restoredNoGen = JsonSerializer.Deserialize<GameActorMessage>(
            JsonSerializer.Serialize<GameActorMessage>(noGen));
        Assert.Null(Assert.IsType<SubmitFleetCommandMessage>(restoredNoGen).ExpectedTickGeneration);

        GameActor actor = new(session, sources, new DateTimeOffset(2026, 5, 1, 0, 0, 0, TimeSpan.Zero));
        Assert.True(actor.StepSingleTick().IsSuccess); // CurrentTick == 1
        Assert.True(actor.StepSingleTick().IsSuccess); // CurrentTick == 2

        // Direct enqueue with stale generation 1 < 2 fails and increments RejectedStaleGenerationCount
        DomainResult staleRes = actor.EnqueueFleetCommand(fleet1, move, expectedTickGeneration: 1);
        Assert.True(staleRes.IsFailure);
        Assert.Equal("GameActor.StaleTickGeneration", staleRes.Error!.Code);
        Assert.Equal(1, actor.RejectedStaleGenerationCount);

        // Fresh generation 2 >= 2 succeeds
        Assert.True(actor.EnqueueFleetCommand(fleet1, move, expectedTickGeneration: 2).IsSuccess);

        // Via mailbox message dispatch: stale generation 0 rejected, fresh generation 5 accepted
        Assert.True(actor.MessageWriter.TryEnqueue(new SubmitFleetCommandMessage(fleet1, move, expectedTickGeneration: 0)));
        Assert.True(actor.MessageWriter.TryEnqueue(withGen));
        Assert.Equal(2, actor.ProcessMessageQuantum(4, new DateTimeOffset(2026, 5, 1, 0, 0, 1, TimeSpan.Zero)));
        Assert.Equal(2, actor.RejectedStaleGenerationCount);
    }

    internal static (BattleSession Session, Dictionary<FleetId, QueuedBotCommandSource> Sources) CreateTestSession(
        SessionId sessionId,
        int maxTicks = 20,
        int seed = 2026,
        int fleetQueueCapacity = int.MaxValue,
        IBotCommandSource? firstFallback = null,
        IBotCommandSource? secondFallback = null)
    {
        FleetId fleet1 = FleetId.Parse("aaaaaaaa-0000-0000-0000-000000000001");
        FleetId fleet2 = FleetId.Parse("aaaaaaaa-0000-0000-0000-000000000002");
        PlayerId player1 = PlayerId.Parse("bbbbbbbb-0000-0000-0000-000000000001");
        PlayerId player2 = PlayerId.Parse("bbbbbbbb-0000-0000-0000-000000000002");
        ShipId ship1 = ShipId.Parse("cccccccc-0000-0000-0000-000000000001");
        ShipId ship2 = ShipId.Parse("cccccccc-0000-0000-0000-000000000002");

        QueuedBotCommandSource source1 = new(firstFallback, fleetQueueCapacity);
        QueuedBotCommandSource source2 = new(secondFallback, fleetQueueCapacity);

        BattleSession session = new BattleScenarioBuilder()
            .WithSession(sessionId, SeasonId.Create("2026-S1"), SectorBounds.CreateFromSize(200.0, 200.0).Value, maxTicks, seed)
            .WithShipClass("fighter", "Fighter", maxHull: 60, maxShield: 40, speed: 5.0, hitboxRadius: 4.0)
            .WithWeapon("torpedo", "Torpedo", damage: 50, missileSpeed: 20.0, blastRadius: 4.0, cooldownTicks: 1)
            .WithFirstFleet(fleet1, player1, source1)
            .WithSecondFleet(fleet2, player2, source2)
            .AddFirstFleetShip(ship1, "fighter", x: 30.0, y: 100.0, direction: 0)
            .AddSecondFleetShip(ship2, "fighter", x: 130.0, y: 100.0, direction: 4)
            .Build();

        return (session, new Dictionary<FleetId, QueuedBotCommandSource>
        {
            [fleet1] = source1,
            [fleet2] = source2,
        });
    }

    private sealed class NonSerializableTestCommand(ShipId shipId) : IBattleCommand
    {
        public ShipId ShipId => shipId;

        public string CommandType => "Test.NonSerializable";

        public DomainResult Execute(IBattleCommandContext context)
        {
            return DomainResult.Success();
        }
    }
}
