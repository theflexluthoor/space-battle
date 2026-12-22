using System.Diagnostics.CodeAnalysis;

using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Execution;

/// <summary>
/// Dedicated OS worker thread executing thread-confined <see cref="GameActor"/> instances via a polymorphic
/// <see cref="IWorkerState"/> loop, decoupled batch dequeuing, fair cooperative <see cref="WorkerScheduler"/>,
/// and non-blocking relay buffers for deadlock-free live migration (LEC04, LEC05, PRAC05).
/// </summary>
public sealed class BattleWorker : IWorkerExecutionContext, IDisposable
{
    private readonly WorkerMailbox<IWorkerTask> _inputMailbox;
    private readonly Dictionary<SessionId, MigrationProxyEntry> _migrationProxies = [];
    private readonly SingleThreadMailbox<OutboundRelayItem> _outboundRelays = new();
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _startedSignal = new(false);
    private readonly TaskCompletionSource _stoppedSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private IWorkerState? _currentState;
    private IWorkerState? _pendingStateTransition;
    private BattleWorker? _softStopEvacuationTarget;
    private long _processedTaskCount;
    private long _faultedTaskCount;
    private int _evictedOrphanCount;
    private int _pendingRelayCount;
    private int _activeMigrationProxyCount;
    private int _threadId;
    private bool _schedulingSuspended;
    private int _softStopRequested;
    private int _softStopEntered;
    private int _hardStopRequested;
    private int _isEvacuating;
    private int _disposed;

    public BattleWorker(
        string workerId,
        TimeProvider timeProvider,
        WorkerOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workerId);
        ArgumentNullException.ThrowIfNull(timeProvider);

        WorkerId = workerId.Trim();
        TimeProvider = timeProvider;
        Options = options ?? WorkerOptions.Default;

        _inputMailbox = new WorkerMailbox<IWorkerTask>(Options.InputQueueCapacity);
        Scheduler = new WorkerScheduler(Options.MaxMessagesPerGameQuantum, Options.OrphanIdleTimeout);
        _currentState = WorkerStates.CreateRunning();

        _thread = new Thread(RunThreadLoop)
        {
            IsBackground = true,
            Name = $"SpaceBattle-Worker-{WorkerId}",
        };
        _thread.Start();
        _startedSignal.Wait();
    }

    public string WorkerId { get; }

    public int ThreadId => Volatile.Read(ref _threadId);

    public TimeProvider TimeProvider { get; }

    public WorkerOptions Options { get; }

    public WorkerScheduler Scheduler { get; }

    public IMessageQueueWriter<IWorkerTask> TaskWriter => _inputMailbox;

    public WorkerStateKind StateKind => Volatile.Read(ref _currentState)?.Kind ?? WorkerStateKind.Stopped;

    public long ProcessedTaskCount => Volatile.Read(ref _processedTaskCount);

    public long FaultedTaskCount => Volatile.Read(ref _faultedTaskCount);

    public int EvictedOrphanCount => Volatile.Read(ref _evictedOrphanCount);

    public int PendingRelayCount => Volatile.Read(ref _pendingRelayCount);

    public int ActiveMigrationProxyCount => Volatile.Read(ref _activeMigrationProxyCount);

    public Task StoppedTask => _stoppedSignal.Task;

    BattleWorker IWorkerExecutionContext.Worker => this;

    int IWorkerExecutionContext.CurrentThreadId => Environment.CurrentManagedThreadId;

    internal int PendingInputCount => _inputMailbox.Count;

    internal bool HasOutboundRelays => _outboundRelays.Count > 0;

    internal bool IsGameSchedulingSuspended => _schedulingSuspended;

    internal bool IsInputCompleted => _inputMailbox.IsAddingCompleted;

    internal bool IsEvacuating => Volatile.Read(ref _isEvacuating) != 0;

    internal bool HasScheduledWork => HasActiveGamesToSchedule || HasOutboundRelays;

    internal bool HasRemainingSoftStopWork => HasOutboundRelays || PendingInputCount > 0 || HasActiveGamesToSchedule;

    private bool HasActiveGamesToSchedule => !_schedulingSuspended && Scheduler.ActiveGameCount > 0;

    public Task TransitionToMoveToAsync(BattleWorker targetWorker)
    {
        ArgumentNullException.ThrowIfNull(targetWorker);
        if (ReferenceEquals(targetWorker, this))
        {
            throw new ArgumentException("Target worker must be different from the current worker.", nameof(targetWorker));
        }

        return EnqueueControlTask(context => context.RequestStateTransition(WorkerStates.CreateMoveTo(targetWorker)));
    }

    public Task TransitionToRunningAsync()
    {
        return EnqueueControlTask(static context => context.RequestStateTransition(WorkerStates.CreateRunning()));
    }

    public async Task SoftStopAsync(BattleWorker? evacuationTarget = null)
    {
        if (ReferenceEquals(evacuationTarget, this))
        {
            throw new ArgumentException("Evacuation target worker must be different from the stopping worker.", nameof(evacuationTarget));
        }

        if (StateKind == WorkerStateKind.Stopped)
        {
            return;
        }

        if (evacuationTarget is not null)
        {
            _ = Interlocked.Exchange(ref _isEvacuating, 1);
            _ = Interlocked.CompareExchange(ref _softStopEvacuationTarget, evacuationTarget, null);
        }

        _ = Interlocked.Exchange(ref _softStopRequested, 1);
        _inputMailbox.CompleteAdding();
        await _stoppedSignal.Task.ConfigureAwait(false);
    }

    public async Task HardStopAsync()
    {
        if (StateKind == WorkerStateKind.Stopped)
        {
            return;
        }

        _ = Interlocked.Exchange(ref _hardStopRequested, 1);
        _inputMailbox.CompleteAdding();
        await _stoppedSignal.Task.ConfigureAwait(false);
    }

    public bool TryGetMigrationProxy(SessionId sessionId, [NotNullWhen(true)] out GameMigrationProxy? proxy)
    {
        if (_migrationProxies.TryGetValue(sessionId, out MigrationProxyEntry entry))
        {
            proxy = entry.Proxy;
            return true;
        }

        proxy = null;
        return false;
    }

    public void InstallMigrationProxy(GameMigrationProxy proxy)
    {
        ArgumentNullException.ThrowIfNull(proxy);
        DateTimeOffset expiresAtUtc = TimeProvider.GetUtcNow().ToUniversalTime() + Options.OrphanIdleTimeout;
        _migrationProxies[proxy.SessionId] = new MigrationProxyEntry(proxy, expiresAtUtc);
        Volatile.Write(ref _activeMigrationProxyCount, _migrationProxies.Count);
    }

    public void RemoveMigrationProxy(SessionId sessionId)
    {
        if (_migrationProxies.Remove(sessionId))
        {
            Volatile.Write(ref _activeMigrationProxyCount, _migrationProxies.Count);
        }
    }

    public void RequestStateTransition(IWorkerState nextState)
    {
        ArgumentNullException.ThrowIfNull(nextState);
        if (Volatile.Read(ref _softStopRequested) != 0)
        {
            return;
        }

        Volatile.Write(ref _pendingStateTransition, nextState);
    }

    public void SuspendGameScheduling()
    {
        _schedulingSuspended = true;
    }

    public void ResumeGameScheduling()
    {
        _schedulingSuspended = false;
    }

    public void ForwardNonBlocking(BattleWorker targetWorker, IWorkerTask task)
    {
        ArgumentNullException.ThrowIfNull(targetWorker);
        ArgumentNullException.ThrowIfNull(task);

        if (targetWorker.IsInputCompleted)
        {
            task.Cancel($"Target worker '{targetWorker.WorkerId}' is stopping or stopped.");
            return;
        }

        if (_outboundRelays.Count > 0 || !targetWorker.TaskWriter.TryEnqueue(task))
        {
            _ = _outboundRelays.TryEnqueue(new OutboundRelayItem(targetWorker, task));
            Volatile.Write(ref _pendingRelayCount, _outboundRelays.Count);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        if (StateKind != WorkerStateKind.Stopped)
        {
            _ = Interlocked.Exchange(ref _hardStopRequested, 1);
            _inputMailbox.CompleteAdding();
        }

        _thread.Join();
        _startedSignal.Dispose();
    }

    internal IWorkerState? ConsumePendingStateTransition()
    {
        if (Volatile.Read(ref _hardStopRequested) != 0)
        {
            return WorkerStates.CreateHardStop();
        }

        if (Volatile.Read(ref _softStopRequested) != 0)
        {
            return Interlocked.Exchange(ref _softStopEntered, 1) == 0
                ? WorkerStates.CreateSoftStop(Volatile.Read(ref _softStopEvacuationTarget))
                : null;
        }

        return Interlocked.Exchange(ref _pendingStateTransition, null);
    }

    internal int DequeueAndExecuteBatch(bool allowIdleWait)
    {
        int executed = 0;

        if (allowIdleWait)
        {
            if (_inputMailbox.TryDequeueWaiting(Options.IdleWaitTimeout, out IWorkerTask? firstTask))
            {
                ExecuteSingleTask(firstTask);
                executed++;
            }
            else
            {
                return 0;
            }
        }

        while (executed < Options.MaxInputBatchSize
            && Volatile.Read(ref _hardStopRequested) == 0
            && Volatile.Read(ref _pendingStateTransition) is null
            && _inputMailbox.TryDequeue(out IWorkerTask? nextTask))
        {
            ExecuteSingleTask(nextTask);
            executed++;
        }

        return executed;
    }

    internal bool DequeueAndRedirectBatch(BattleWorker targetWorker, bool allowIdleWait)
    {
        int processed = 0;

        if (allowIdleWait)
        {
            if (_inputMailbox.TryDequeueWaiting(Options.IdleWaitTimeout, out IWorkerTask? firstTask))
            {
                RedirectOrExecuteSingle(firstTask, targetWorker);
                processed++;
            }
            else
            {
                return false;
            }
        }

        while (processed < Options.MaxInputBatchSize
            && Volatile.Read(ref _hardStopRequested) == 0
            && Volatile.Read(ref _pendingStateTransition) is null
            && _inputMailbox.TryDequeue(out IWorkerTask? nextTask))
        {
            RedirectOrExecuteSingle(nextTask, targetWorker);
            processed++;
        }

        return processed > 0;
    }

    internal bool RunSchedulerQuantumAndSweepOrphans()
    {
        DateTimeOffset nowUtc = TimeProvider.GetUtcNow();
        bool ranQuantum = Scheduler.RunOneQuantum(nowUtc);

        IReadOnlyList<SessionId> evicted = Scheduler.SweepOrphanedGames(nowUtc);
        if (evicted.Count > 0)
        {
            Interlocked.Add(ref _evictedOrphanCount, evicted.Count);
        }

        SweepExpiredMigrationProxies(nowUtc);
        return ranQuantum;
    }

    internal void SweepExpiredMigrationProxies(DateTimeOffset nowUtc)
    {
        if (_migrationProxies.Count == 0)
        {
            return;
        }

        DateTimeOffset normalizedNow = nowUtc.ToUniversalTime();
        List<SessionId>? expired = null;

        foreach (KeyValuePair<SessionId, MigrationProxyEntry> pair in _migrationProxies)
        {
            if (normalizedNow >= pair.Value.ExpiresAtUtc)
            {
                expired ??= [];
                expired.Add(pair.Key);
            }
        }

        if (expired is not null)
        {
            for (int index = 0; index < expired.Count; index++)
            {
                _ = _migrationProxies.Remove(expired[index]);
            }

            Volatile.Write(ref _activeMigrationProxyCount, _migrationProxies.Count);
        }
    }

    internal bool FlushOutboundRelays()
    {
        if (_outboundRelays.Count == 0)
        {
            return false;
        }

        IReadOnlyList<OutboundRelayItem> snapshot = _outboundRelays.DrainAll();
        HashSet<BattleWorker> blockedTargets = new(ReferenceEqualityComparer.Instance);
        bool flushedAny = false;

        for (int index = 0; index < snapshot.Count; index++)
        {
            OutboundRelayItem item = snapshot[index];
            if (item.TargetWorker.IsInputCompleted)
            {
                item.Task.Cancel($"Target worker '{item.TargetWorker.WorkerId}' is stopping or stopped.");
                flushedAny = true;
                continue;
            }

            if (blockedTargets.Contains(item.TargetWorker))
            {
                _ = _outboundRelays.TryEnqueue(item);
                continue;
            }

            if (item.TargetWorker.TaskWriter.TryEnqueue(item.Task))
            {
                flushedAny = true;
            }
            else
            {
                _ = blockedTargets.Add(item.TargetWorker);
                _ = _outboundRelays.TryEnqueue(item);
            }
        }

        Volatile.Write(ref _pendingRelayCount, _outboundRelays.Count);
        return flushedAny;
    }

    internal void EvacuateAllGames(BattleWorker targetWorker)
    {
        IReadOnlyList<GameActor> games = Scheduler.GetAllGamesOrdered();
        int fromThreadId = Environment.CurrentManagedThreadId;

        for (int index = 0; index < games.Count; index++)
        {
            GameActor actor = games[index];
            _ = Scheduler.TryRemoveGame(actor.SessionId, out _);

            long nextGeneration = actor.IncrementGeneration();
            int atTick = actor.Session.CurrentTick;
            InstallMigrationProxy(new GameMigrationProxy(actor.SessionId, targetWorker, nextGeneration));

            AcceptMigratedGameTask acceptTask = new(
                actor,
                fromWorkerId: WorkerId,
                fromThreadId,
                atTick,
                nextGeneration,
                completionSource: null);
            ForwardNonBlocking(targetWorker, acceptTask);
        }
    }

    internal void CompleteInputMailbox()
    {
        _inputMailbox.CompleteAdding();
    }

    internal void CancelRemainingTasks(string reason)
    {
        IReadOnlyList<IWorkerTask> remainingInput = _inputMailbox.DrainAll();
        for (int index = 0; index < remainingInput.Count; index++)
        {
            remainingInput[index].Cancel(reason);
        }

        IReadOnlyList<OutboundRelayItem> remainingRelays = _outboundRelays.DrainAll();
        Volatile.Write(ref _pendingRelayCount, 0);
        for (int index = 0; index < remainingRelays.Count; index++)
        {
            remainingRelays[index].Task.Cancel(reason);
        }
    }

    public Task EnqueueControlTask(Action<IWorkerExecutionContext> action)
    {
        ArgumentNullException.ThrowIfNull(action);

        TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ControlWorkerTask task = new(
            context =>
            {
                action(context);
                _ = completion.TrySetResult();
            },
            reason => _ = completion.TrySetException(new OperationCanceledException(reason)));

        if (!_inputMailbox.TryEnqueue(task))
        {
            _ = completion.TrySetException(
                new InvalidOperationException($"Worker '{WorkerId}' cannot accept tasks because its mailbox is closed or full."));
        }

        return completion.Task;
    }

    public Task<TResult> EnqueueControlQuery<TResult>(Func<IWorkerExecutionContext, TResult> query)
    {
        ArgumentNullException.ThrowIfNull(query);

        TaskCompletionSource<TResult> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ControlWorkerTask task = new(
            context =>
            {
                TResult value = query(context);
                _ = completion.TrySetResult(value);
            },
            reason => _ = completion.TrySetException(new OperationCanceledException(reason)));

        if (!_inputMailbox.TryEnqueue(task))
        {
            _ = completion.TrySetException(
                new InvalidOperationException($"Worker '{WorkerId}' cannot accept tasks because its mailbox is closed or full."));
        }

        return completion.Task;
    }

    private void RedirectOrExecuteSingle(IWorkerTask task, BattleWorker targetWorker)
    {
        if (task is not ISessionWorkerTask sessionTask)
        {
            ExecuteSingleTask(task);
            return;
        }

        if (sessionTask.HopCount >= Options.MaxForwardingHops)
        {
            sessionTask.Cancel($"MoveTo hop limit ({Options.MaxForwardingHops}) exceeded on worker '{WorkerId}'.");
            return;
        }

        ForwardNonBlocking(targetWorker, sessionTask.WithIncrementedHop());
    }

    private void ExecuteSingleTask(IWorkerTask task)
    {
        try
        {
            task.Execute(this);
        }
        catch (Exception ex)
        {
            Interlocked.Increment(ref _faultedTaskCount);
            task.Cancel($"Worker task faulted ({ex.GetType().Name}): {ex.Message}");
        }
        finally
        {
            Interlocked.Increment(ref _processedTaskCount);
        }
    }

    private void RunThreadLoop()
    {
        const int maxConsecutiveLoopFaults = 8;
        int consecutiveFaults = 0;

        Volatile.Write(ref _threadId, Environment.CurrentManagedThreadId);
        _startedSignal.Set();

        try
        {
            while (true)
            {
                IWorkerState? current = Volatile.Read(ref _currentState);
                if (current is null)
                {
                    break;
                }

                IWorkerState? urgentTransition = ConsumePendingStateTransition();
                if (urgentTransition is not null)
                {
                    Volatile.Write(ref _currentState, urgentTransition);
                    current = urgentTransition;
                }

                try
                {
                    IWorkerState? next = current.ProcessIteration(this);
                    consecutiveFaults = 0;
                    if (!ReferenceEquals(next, current))
                    {
                        Volatile.Write(ref _currentState, next);
                    }
                }
                catch
                {
                    _ = Interlocked.Increment(ref _faultedTaskCount);
                    consecutiveFaults++;
                    if (Volatile.Read(ref _hardStopRequested) != 0
                        || consecutiveFaults >= maxConsecutiveLoopFaults)
                    {
                        break;
                    }

                    Thread.Yield();
                }
            }
        }
        finally
        {
            CompleteInputMailbox();
            CancelRemainingTasks("Worker thread terminated.");
            Volatile.Write(ref _currentState, null);
            _ = _stoppedSignal.TrySetResult();
        }
    }

    private readonly record struct OutboundRelayItem(BattleWorker TargetWorker, IWorkerTask Task);

    private readonly record struct MigrationProxyEntry(GameMigrationProxy Proxy, DateTimeOffset ExpiresAtUtc);

    private sealed class ControlWorkerTask : IWorkerTask
    {
        private readonly Action<IWorkerExecutionContext> _action;
        private readonly Action<string> _cancelAction;

        internal ControlWorkerTask(Action<IWorkerExecutionContext> action, Action<string> cancelAction)
        {
            _action = action;
            _cancelAction = cancelAction;
        }

        public void Execute(IWorkerExecutionContext context)
        {
            _action(context);
        }

        public void Cancel(string reason)
        {
            _cancelAction(reason);
        }
    }
}

/// <summary>
/// Internal handoff task delivering a migrated <see cref="GameActor"/> onto its target <see cref="BattleWorker"/> thread
/// with happens-before memory visibility guaranteed by the target worker's mailbox.
/// </summary>
internal sealed class AcceptMigratedGameTask : ISessionWorkerTask
{
    private readonly GameActor _actor;
    private readonly string _fromWorkerId;
    private readonly int _fromThreadId;
    private readonly int _atTick;
    private readonly long _generation;
    private readonly TaskCompletionSource<DomainResult<BattleSessionMigratedEvent>>? _completionSource;
    private bool _registered;

    internal AcceptMigratedGameTask(
        GameActor actor,
        string fromWorkerId,
        int fromThreadId,
        int atTick,
        long generation,
        TaskCompletionSource<DomainResult<BattleSessionMigratedEvent>>? completionSource,
        int hopCount = 0)
    {
        _actor = actor;
        _fromWorkerId = fromWorkerId;
        _fromThreadId = fromThreadId;
        _atTick = atTick;
        _generation = generation;
        _completionSource = completionSource;
        HopCount = hopCount;
    }

    public SessionId TargetSessionId => _actor.SessionId;

    public int HopCount { get; }

    public void Execute(IWorkerExecutionContext context)
    {
        int toThreadId = context.CurrentThreadId;
        context.RemoveMigrationProxy(TargetSessionId);
        _actor.MarkActivity(context.TimeProvider.GetUtcNow());
        context.Scheduler.RegisterGame(_actor);
        _registered = true;

        BattleSessionMigratedEvent migratedEvent = new(
            Guid.NewGuid(),
            context.TimeProvider.GetUtcNow(),
            TargetSessionId,
            _fromWorkerId,
            context.WorkerId,
            _fromThreadId,
            toThreadId,
            _atTick,
            _generation);
        _actor.RecordMigrationEvent(migratedEvent);
        _actor.OwnerUpdatedCallback?.Invoke(context.Worker, _generation, toThreadId);

        _ = _completionSource?.TrySetResult(DomainResult.Success(migratedEvent));
    }

    public void Cancel(string reason)
    {
        if (!_registered)
        {
            _actor.MarkClosed();
        }

        _ = _completionSource?.TrySetResult(
            DomainResult.Failure<BattleSessionMigratedEvent>("Execution.MigrationCancelled", reason));
    }

    public ISessionWorkerTask WithIncrementedHop()
    {
        return new AcceptMigratedGameTask(
            _actor,
            _fromWorkerId,
            _fromThreadId,
            _atTick,
            _generation,
            _completionSource,
            HopCount + 1);
    }
}
