using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;

using SpaceBattle.BattleCore.Session;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Execution;

/// <summary>
/// Container returned by a session restorer factory during <see cref="BattleExecutionServer.RestoreFromSnapshotAsync"/>.
/// </summary>
public sealed record RestoredBattleSessionRegistration
{
    public RestoredBattleSessionRegistration(
        BattleSession session,
        IReadOnlyDictionary<FleetId, QueuedBotCommandSource> fleetCommandSources)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(fleetCommandSources);

        Session = session;
        FleetCommandSources = fleetCommandSources;
    }

    public BattleSession Session { get; }

    public IReadOnlyDictionary<FleetId, QueuedBotCommandSource> FleetCommandSources { get; }
}

/// <summary>
/// Multi-threaded actor server coordinating a dynamic pool of <see cref="BattleWorker"/> threads,
/// O(1) endpoint session routing, dynamic scale-up/scale-down with game evacuation,
/// and graceful shutdown with JSON snapshot capture and deterministic restoration (LEC04, LEC05, PRAC05).
/// </summary>
public sealed class BattleExecutionServer : IDisposable
{
    private readonly Lock _topologyLock = new();
    private readonly Dictionary<string, BattleWorker> _workers = new(StringComparer.Ordinal);
    private readonly Dictionary<BattleWorker, int> _activeEvacuationTargets = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<string> _drainingWorkers = new(StringComparer.Ordinal);
    private readonly HashSet<SessionId> _reservedSessions = [];
    private readonly ConcurrentDictionary<SessionId, BattleSessionExecutionProxy> _sessions = new();
    private readonly TimeProvider _timeProvider;
    private readonly WorkerOptions _workerOptions;
    private int _acceptingUserMessages = 1;
    private long _inFlightSubmissions;
    private int _roundRobinCursor;
    private int _disposed;

    public BattleExecutionServer(
        TimeProvider timeProvider,
        WorkerOptions? workerOptions = null,
        int initialWorkerCount = 1)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);

        if (initialWorkerCount <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(initialWorkerCount),
                initialWorkerCount,
                "InitialWorkerCount must be strictly positive.");
        }

        _timeProvider = timeProvider;
        _workerOptions = workerOptions ?? WorkerOptions.Default;

        for (int index = 1; index <= initialWorkerCount; index++)
        {
            string workerId = string.Format(CultureInfo.InvariantCulture, "worker-{0}", index);
            _workers.Add(workerId, new BattleWorker(workerId, _timeProvider, _workerOptions));
        }
    }

    private BattleExecutionServer(
        TimeProvider timeProvider,
        WorkerOptions workerOptions,
        IReadOnlyList<string> workerIds)
    {
        _timeProvider = timeProvider;
        _workerOptions = workerOptions;

        for (int index = 0; index < workerIds.Count; index++)
        {
            string workerId = workerIds[index];
            _workers.Add(workerId, new BattleWorker(workerId, _timeProvider, _workerOptions));
        }
    }

    public bool IsAcceptingUserMessages => Volatile.Read(ref _acceptingUserMessages) != 0;

    public IReadOnlyList<string> WorkerIds
    {
        get
        {
            using (_topologyLock.EnterScope())
            {
                string[] ids = _workers.Keys.OrderBy(static id => id, StringComparer.Ordinal).ToArray();
                return Array.AsReadOnly(ids);
            }
        }
    }

    public BattleWorker GetWorker(string workerId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workerId);

        using (_topologyLock.EnterScope())
        {
            if (!_workers.TryGetValue(workerId.Trim(), out BattleWorker? worker))
            {
                throw new KeyNotFoundException($"Worker '{workerId}' does not exist in this server.");
            }

            return worker;
        }
    }

    public BattleWorker AddWorker(string workerId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workerId);

        string normalizedId = workerId.Trim();
        using (_topologyLock.EnterScope())
        {
            if (!IsAcceptingUserMessages)
            {
                throw new InvalidOperationException("Cannot add workers while server is shutting down.");
            }

            if (_workers.ContainsKey(normalizedId))
            {
                throw new InvalidOperationException($"Worker '{normalizedId}' already exists.");
            }

            BattleWorker worker = new(normalizedId, _timeProvider, _workerOptions);
            _workers.Add(normalizedId, worker);
            return worker;
        }
    }

    public async Task<DomainResult> RemoveWorkerAsync(
        string workerId,
        string? evacuationTargetWorkerId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workerId);
        cancellationToken.ThrowIfCancellationRequested();

        string normalizedId = workerId.Trim();
        BattleWorker departingWorker;
        BattleWorker evacuationTarget;

        using (_topologyLock.EnterScope())
        {
            if (!_workers.TryGetValue(normalizedId, out BattleWorker? foundDeparting))
            {
                return DomainResult.Failure(
                    "ExecutionServer.WorkerNotFound",
                    $"Worker '{normalizedId}' was not found.");
            }

            if (_drainingWorkers.Contains(normalizedId))
            {
                return DomainResult.Failure(
                    "ExecutionServer.WorkerAlreadyRemoving",
                    $"Worker '{normalizedId}' is already being removed.");
            }

            if (_activeEvacuationTargets.ContainsKey(foundDeparting))
            {
                return DomainResult.Failure(
                    "ExecutionServer.WorkerIsEvacuationTarget",
                    $"Worker '{normalizedId}' is currently receiving evacuated sessions.");
            }

            if (_workers.Count <= 1)
            {
                return DomainResult.Failure(
                    "ExecutionServer.CannotRemoveLastWorker",
                    "Cannot remove the last remaining worker from the server.");
            }

            if (evacuationTargetWorkerId is not null)
            {
                string normalizedTarget = evacuationTargetWorkerId.Trim();
                if (string.Equals(normalizedTarget, normalizedId, StringComparison.Ordinal)
                    || _drainingWorkers.Contains(normalizedTarget)
                    || !_workers.TryGetValue(normalizedTarget, out BattleWorker? explicitTarget))
                {
                    return DomainResult.Failure(
                        "ExecutionServer.InvalidEvacuationTarget",
                        $"Evacuation target worker '{evacuationTargetWorkerId}' is invalid.");
                }

                evacuationTarget = explicitTarget;
            }
            else
            {
                evacuationTarget = _workers
                    .Where(pair => !string.Equals(pair.Key, normalizedId, StringComparison.Ordinal)
                        && !_drainingWorkers.Contains(pair.Key))
                    .OrderBy(static pair => pair.Key, StringComparer.Ordinal)
                    .First()
                    .Value;
            }

            departingWorker = foundDeparting;
            _ = _drainingWorkers.Add(normalizedId);
            _activeEvacuationTargets[evacuationTarget] = _activeEvacuationTargets.GetValueOrDefault(evacuationTarget) + 1;
        }

        Task removalTask = CompleteWorkerRemovalAsync(normalizedId, departingWorker, evacuationTarget);
        _ = removalTask.ContinueWith(
            static task => _ = task.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        await removalTask.WaitAsync(cancellationToken).ConfigureAwait(false);
        return DomainResult.Success();
    }

    private async Task CompleteWorkerRemovalAsync(
        string normalizedId,
        BattleWorker departingWorker,
        BattleWorker evacuationTarget)
    {
        try
        {
            await departingWorker.SoftStopAsync(evacuationTarget).ConfigureAwait(false);
            departingWorker.Dispose();

            // Barrier on evacuationTarget ensures all evacuated AcceptMigratedGameTasks have executed
            // and updated every BattleSessionExecutionProxy owner reference before removal completes.
            await evacuationTarget.EnqueueControlTask(static _ => { }).ConfigureAwait(false);
        }
        finally
        {
            using (_topologyLock.EnterScope())
            {
                _ = _drainingWorkers.Remove(normalizedId);
                _ = _workers.Remove(normalizedId);
                int remaining = _activeEvacuationTargets[evacuationTarget] - 1;
                if (remaining == 0)
                {
                    _ = _activeEvacuationTargets.Remove(evacuationTarget);
                }
                else
                {
                    _activeEvacuationTargets[evacuationTarget] = remaining;
                }
            }
        }
    }

    public async Task<BattleSessionExecutionProxy> RegisterGameAsync(
        GameActor actor,
        string? preferredWorkerId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        cancellationToken.ThrowIfCancellationRequested();

        BattleWorker targetWorker = ResolveAndReserveTargetWorker(actor.SessionId, preferredWorkerId);
        BattleSessionExecutionProxy proxy;
        try
        {
            proxy = await BattleSessionExecutionProxy
                .AttachAsync(actor, targetWorker, cancellationToken)
                .ConfigureAwait(false);
        }
        catch
        {
            using (_topologyLock.EnterScope())
            {
                _ = _reservedSessions.Remove(actor.SessionId);
            }

            throw;
        }

        _sessions[actor.SessionId] = proxy;
        return proxy;
    }

    public bool TryGetSessionRunner(
        SessionId sessionId,
        [NotNullWhen(true)] out IBattleSessionRunner? runner)
    {
        if (_sessions.TryGetValue(sessionId, out BattleSessionExecutionProxy? proxy))
        {
            runner = proxy;
            return true;
        }

        runner = null;
        return false;
    }

    public bool TryUnregisterSession(SessionId sessionId)
    {
        using (_topologyLock.EnterScope())
        {
            bool removedSession = _sessions.TryRemove(sessionId, out _);
            bool removedReservation = _reservedSessions.Remove(sessionId);
            return removedSession || removedReservation;
        }
    }

    public DomainResult TrySubmitUserMessage(SessionId sessionId, GameActorMessage message)
    {
        if (sessionId.IsEmpty)
        {
            return DomainResult.Failure("ExecutionServer.EmptySessionId", "SessionId cannot be empty.");
        }

        ArgumentNullException.ThrowIfNull(message);

        _ = Interlocked.Increment(ref _inFlightSubmissions);
        try
        {
            if (!IsAcceptingUserMessages)
            {
                return DomainResult.Failure(
                    "ExecutionServer.ShuttingDown",
                    "Endpoint rejected user message because server is shutting down.");
            }

            if (!_sessions.TryGetValue(sessionId, out BattleSessionExecutionProxy? proxy))
            {
                return DomainResult.Failure(
                    "ExecutionServer.SessionNotFound",
                    $"Session '{sessionId}' is not registered on this server.");
            }

            return proxy.TryEnqueueMessage(message);
        }
        finally
        {
            _ = Interlocked.Decrement(ref _inFlightSubmissions);
        }
    }

    public async Task<ServerExecutionSnapshot> CaptureSnapshotAndShutdownAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        BattleWorker[] workers;
        string[] workerIds;
        using (_topologyLock.EnterScope())
        {
            _ = Interlocked.Exchange(ref _acceptingUserMessages, 0);
        }

        // Wait for any caller that passed IsAcceptingUserMessages before the shutdown flip,
        // and any in-flight RemoveWorkerAsync evacuation, before capturing snapshots.
        SpinWait.SpinUntil(() => Volatile.Read(ref _inFlightSubmissions) == 0);

        while (true)
        {
            using (_topologyLock.EnterScope())
            {
                if (_drainingWorkers.Count == 0)
                {
                    workers = _workers.Values.OrderBy(static w => w.WorkerId, StringComparer.Ordinal).ToArray();
                    workerIds = workers.Select(static w => w.WorkerId).ToArray();
                    _workers.Clear();
                    break;
                }
            }

            await Task.Delay(1, cancellationToken).ConfigureAwait(false);
        }

        if (workers.Length > 0)
        {
            Task[] suspendTasks = workers
                .Select(static worker => worker.EnqueueControlTask(static context => context.SuspendGameScheduling()))
                .ToArray();
            await Task.WhenAll(suspendTasks).WaitAsync(cancellationToken).ConfigureAwait(false);

            // Second barrier settles any in-flight AcceptMigratedGameTasks before capturing snapshots.
            Task[] settleTasks = workers
                .Select(static worker => worker.EnqueueControlTask(static _ => { }))
                .ToArray();
            await Task.WhenAll(settleTasks).WaitAsync(cancellationToken).ConfigureAwait(false);

            Task<GameExecutionSnapshot[]>[] snapshotTasks = workers
                .Select(static worker => worker.EnqueueControlQuery(static context =>
                {
                    IReadOnlyList<GameActor> games = context.Scheduler.GetAllGamesOrdered();
                    GameExecutionSnapshot[] captured = new GameExecutionSnapshot[games.Count];
                    for (int index = 0; index < games.Count; index++)
                    {
                        captured[index] = games[index].CaptureSnapshot(context.WorkerId);
                    }

                    return captured;
                }))
                .ToArray();
            GameExecutionSnapshot[][] perWorkerSnapshots = await Task.WhenAll(snapshotTasks)
                .WaitAsync(cancellationToken)
                .ConfigureAwait(false);

            Task[] stopTasks = workers.Select(static worker => worker.SoftStopAsync()).ToArray();
            await Task.WhenAll(stopTasks).WaitAsync(cancellationToken).ConfigureAwait(false);

            for (int index = 0; index < workers.Length; index++)
            {
                workers[index].Dispose();
            }

            List<GameExecutionSnapshot> allSnapshots = [];
            for (int index = 0; index < perWorkerSnapshots.Length; index++)
            {
                allSnapshots.AddRange(perWorkerSnapshots[index]);
            }

            return new ServerExecutionSnapshot(_timeProvider.GetUtcNow(), workerIds, allSnapshots);
        }

        return new ServerExecutionSnapshot(_timeProvider.GetUtcNow(), workerIds, []);
    }

    public static async Task<BattleExecutionServer> RestoreFromSnapshotAsync(
        ServerExecutionSnapshot snapshot,
        Func<GameExecutionSnapshot, RestoredBattleSessionRegistration> sessionRestorer,
        TimeProvider timeProvider,
        WorkerOptions? workerOptions = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(sessionRestorer);
        ArgumentNullException.ThrowIfNull(timeProvider);
        cancellationToken.ThrowIfCancellationRequested();

        IReadOnlyList<string> workerIds = snapshot.WorkerIds.Count > 0
            ? snapshot.WorkerIds
            : new[] { "worker-1" };

        BattleExecutionServer server = new(timeProvider, workerOptions ?? WorkerOptions.Default, workerIds);
        HashSet<string> availableWorkers = new(workerIds, StringComparer.Ordinal);

        try
        {
            for (int gameIndex = 0; gameIndex < snapshot.Games.Count; gameIndex++)
            {
                GameExecutionSnapshot gameSnapshot = snapshot.Games[gameIndex];
                RestoredBattleSessionRegistration registration = sessionRestorer(gameSnapshot)
                    ?? throw new InvalidOperationException(
                        $"Session restorer returned null for session '{gameSnapshot.SessionId}'.");

                BattleSession session = registration.Session;
                IReadOnlyDictionary<FleetId, QueuedBotCommandSource> fleetSources = registration.FleetCommandSources;

                Dictionary<int, IReadOnlyList<QueuedFleetCommand>> commandsByTick = [];
                for (int c = 0; c < gameSnapshot.ExecutedCommands.Count; c++)
                {
                    ExecutedTickCommands batch = gameSnapshot.ExecutedCommands[c];
                    if (batch.TickNumber > gameSnapshot.CurrentTick || !commandsByTick.TryAdd(batch.TickNumber, batch.Commands))
                    {
                        throw new InvalidOperationException(
                            $"Invalid executed command batch at tick {batch.TickNumber} for session '{gameSnapshot.SessionId}'.");
                    }
                }

                for (int tick = 1; tick <= gameSnapshot.CurrentTick; tick++)
                {
                    if (commandsByTick.TryGetValue(tick, out IReadOnlyList<QueuedFleetCommand>? tickCommands))
                    {
                        for (int idx = 0; idx < tickCommands.Count; idx++)
                        {
                            QueuedFleetCommand cmd = tickCommands[idx];
                            if (!fleetSources[cmd.FleetId].TryEnqueueCommand(cmd.Command))
                            {
                                throw new InvalidOperationException(
                                    $"Failed to enqueue replay command at tick {tick} for fleet '{cmd.FleetId}' in session '{gameSnapshot.SessionId}'.");
                            }
                        }
                    }

                    DomainResult<TickExecutionReport> stepResult = session.StepTick();
                    if (stepResult.IsFailure)
                    {
                        throw new InvalidOperationException(
                            $"Failed to replay tick {tick} for session '{gameSnapshot.SessionId}': {stepResult.Error.Message}");
                    }
                }

                string expectedRadarJson = JsonSerializer.Serialize(gameSnapshot.RadarSnapshot);
                string actualRadarJson = JsonSerializer.Serialize(session.CaptureRadarSnapshot());
                if (!string.Equals(expectedRadarJson, actualRadarJson, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException(
                        $"Replay divergence detected for session '{gameSnapshot.SessionId}' at tick {gameSnapshot.CurrentTick}.");
                }

                GameActor restoredActor = new(session, fleetSources, snapshot.CapturedAtUtc);
                restoredActor.RestoreMetadata(gameSnapshot.Generation, gameSnapshot.ExecutedCommands);

                for (int f = 0; f < gameSnapshot.PendingFleetCommands.Count; f++)
                {
                    QueuedFleetCommand pendingCmd = gameSnapshot.PendingFleetCommands[f];
                    DomainResult enqueuePending = restoredActor.EnqueueFleetCommand(pendingCmd.FleetId, pendingCmd.Command);
                    if (enqueuePending.IsFailure)
                    {
                        throw new InvalidOperationException(
                            $"Failed to enqueue pending fleet command for session '{gameSnapshot.SessionId}': {enqueuePending.Error.Code} – {enqueuePending.Error.Message}");
                    }
                }

                for (int m = 0; m < gameSnapshot.PendingMessages.Count; m++)
                {
                    // Restored GameActor uses unbounded capacity (int.MaxValue) and validated non-null snapshot entries.
                    _ = restoredActor.MessageWriter.TryEnqueue(gameSnapshot.PendingMessages[m]);
                }

                string? preferredWorker = availableWorkers.Contains(gameSnapshot.WorkerId)
                    ? gameSnapshot.WorkerId
                    : null;
                _ = await server.RegisterGameAsync(restoredActor, preferredWorker, cancellationToken).ConfigureAwait(false);
            }

            return server;
        }
        catch
        {
            server.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        BattleWorker[] workers;
        using (_topologyLock.EnterScope())
        {
            _ = Interlocked.Exchange(ref _acceptingUserMessages, 0);
            workers = _workers.Values.ToArray();
            _workers.Clear();
        }

        for (int index = 0; index < workers.Length; index++)
        {
            workers[index].Dispose();
        }
    }

    private BattleWorker ResolveAndReserveTargetWorker(SessionId sessionId, string? preferredWorkerId)
    {
        using (_topologyLock.EnterScope())
        {
            if (!IsAcceptingUserMessages || _workers.Count == 0)
            {
                throw new InvalidOperationException("Cannot register games while server is shutting down.");
            }

            if (_reservedSessions.Contains(sessionId))
            {
                throw new InvalidOperationException($"Session '{sessionId}' is already registered.");
            }

            BattleWorker selected;
            if (preferredWorkerId is not null)
            {
                string normalized = preferredWorkerId.Trim();
                if (_drainingWorkers.Contains(normalized)
                    || !_workers.TryGetValue(normalized, out BattleWorker? explicitWorker))
                {
                    throw new KeyNotFoundException($"Worker '{preferredWorkerId}' does not exist in this server.");
                }

                selected = explicitWorker;
            }
            else
            {
                BattleWorker[] ordered = _workers.Values
                    .Where(worker => !_drainingWorkers.Contains(worker.WorkerId))
                    .OrderBy(static worker => worker.WorkerId, StringComparer.Ordinal)
                    .ToArray();
                int index = Interlocked.Increment(ref _roundRobinCursor) - 1;
                selected = ordered[(uint)index % (uint)ordered.Length];
            }

            _ = _reservedSessions.Add(sessionId);
            return selected;
        }
    }
}
