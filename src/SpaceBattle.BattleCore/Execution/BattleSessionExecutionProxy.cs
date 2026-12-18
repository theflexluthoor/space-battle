using SpaceBattle.BattleCore.Abstractions;
using SpaceBattle.BattleCore.Session;
using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Execution;

/// <summary>
/// Active Object / Deadlock-Free Proxy implementing <see cref="IBattleSessionRunner"/>.
/// Marshals every operation onto the session's owning <see cref="BattleWorker"/> thread (Thread Confinement)
/// and coordinates zero-lock live migration with <see cref="GameMigrationProxy"/> forwarding.
/// </summary>
public sealed class BattleSessionExecutionProxy : IBattleSessionRunner
{
    private const int MaxEnqueueAttempts = 32;

    private BattleWorker _ownerWorker;
    private long _migrationGeneration;
    private int _lastExecutedThreadId;

    private BattleSessionExecutionProxy(SessionId sessionId, BattleWorker initialWorker)
    {
        SessionId = sessionId;
        _ownerWorker = initialWorker;
        _lastExecutedThreadId = initialWorker.ThreadId;
    }

    public SessionId SessionId { get; }

    public string CurrentWorkerId => Volatile.Read(ref _ownerWorker).WorkerId;

    public int LastExecutedThreadId => Volatile.Read(ref _lastExecutedThreadId);

    public long MigrationGeneration => Volatile.Read(ref _migrationGeneration);

    internal BattleWorker CurrentOwnerWorker => Volatile.Read(ref _ownerWorker);

    public static async Task<BattleSessionExecutionProxy> AttachAsync(
        GameActor actor,
        BattleWorker initialWorker,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(initialWorker);
        cancellationToken.ThrowIfCancellationRequested();

        BattleSessionExecutionProxy proxy = new(actor.SessionId, initialWorker);
        actor.OwnerUpdatedCallback = proxy.UpdateOwner;

        await initialWorker.EnqueueControlTask(context =>
        {
            actor.MarkActivity(context.TimeProvider.GetUtcNow());
            context.Scheduler.RegisterGame(actor);
            proxy.UpdateLastExecutedThreadId(context.CurrentThreadId);
        }).WaitAsync(cancellationToken).ConfigureAwait(false);

        return proxy;
    }

    public Task<DomainResult<TickExecutionReport>> StepTickAsync(CancellationToken cancellationToken = default)
    {
        return DispatchResultOperation(
            static (actor, context) =>
            {
                DateTimeOffset nowUtc = context.TimeProvider.GetUtcNow();
                if (!context.Worker.IsGameSchedulingSuspended && actor.HasPendingMessages)
                {
                    _ = actor.ProcessMessageQuantum(context.Options.MaxMessagesPerGameQuantum, nowUtc);
                }

                actor.MarkActivity(nowUtc);
                return actor.StepSingleTick();
            },
            static (code, reason) => DomainResult.Failure<TickExecutionReport>(code, reason),
            cancellationToken);
    }

    public Task<DomainResult> SubmitCommandAsync(
        FleetId fleetId,
        IBattleCommand command,
        CancellationToken cancellationToken = default)
    {
        if (fleetId.IsEmpty)
        {
            throw new ArgumentException("FleetId cannot be empty.", nameof(fleetId));
        }

        ArgumentNullException.ThrowIfNull(command);

        return DispatchResultOperation(
            (actor, context) =>
            {
                actor.MarkActivity(context.TimeProvider.GetUtcNow());
                return actor.EnqueueFleetCommand(fleetId, command);
            },
            static (code, reason) => DomainResult.Failure(code, reason),
            cancellationToken);
    }

    public Task<SectorRadarSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
    {
        return DispatchQueryOperation(
            static (actor, _) => actor.Session.CaptureRadarSnapshot(),
            cancellationToken);
    }

    public Task<DomainResult<BattleSessionMigratedEvent>> MigrateToAsync(
        BattleWorker targetWorker,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(targetWorker);
        cancellationToken.ThrowIfCancellationRequested();

        TaskCompletionSource<DomainResult<BattleSessionMigratedEvent>> completion =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        MigrateSessionTask task = new(SessionId, this, targetWorker, completion);

        if (!TrySubmitToOwner(task))
        {
            _ = completion.TrySetResult(DomainResult.Failure<BattleSessionMigratedEvent>(
                "Execution.WorkerUnavailable",
                $"Owning worker '{CurrentWorkerId}' cannot accept migration request for session '{SessionId}'."));
        }

        return completion.Task.WaitAsync(cancellationToken);
    }

    public Task<IReadOnlyList<IDomainEvent>> DrainMigrationEventsAsync(CancellationToken cancellationToken = default)
    {
        return DispatchQueryOperation(
            static (actor, _) => actor.DrainMigrationEvents(),
            cancellationToken);
    }

    public DomainResult TryEnqueueMessage(GameActorMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        EnqueueActorMessageTask task = new(SessionId, message);
        return TrySubmitToOwner(task)
            ? DomainResult.Success()
            : DomainResult.Failure(
                "Execution.WorkerUnavailable",
                $"Owning worker '{CurrentWorkerId}' cannot accept messages for session '{SessionId}'.");
    }

    internal void UpdateOwner(BattleWorker newOwner, long generation, int threadId)
    {
        Volatile.Write(ref _ownerWorker, newOwner);
        Volatile.Write(ref _migrationGeneration, generation);
        Volatile.Write(ref _lastExecutedThreadId, threadId);
    }

    internal void UpdateLastExecutedThreadId(int threadId)
    {
        Volatile.Write(ref _lastExecutedThreadId, threadId);
    }

    private Task<TResult> DispatchResultOperation<TResult>(
        Func<GameActor, IWorkerExecutionContext, TResult> operation,
        Func<string, string, TResult> failureFactory,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        TaskCompletionSource<TResult> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        DelegateSessionTask<TResult> task = new(
            SessionId,
            this,
            operation,
            completion,
            onFailure: (code, reason) => _ = completion.TrySetResult(failureFactory(code, reason)));

        if (!TrySubmitToOwner(task))
        {
            _ = completion.TrySetResult(failureFactory(
                "Execution.WorkerUnavailable",
                $"Owning worker '{CurrentWorkerId}' cannot accept tasks for session '{SessionId}'."));
        }

        return completion.Task.WaitAsync(cancellationToken);
    }

    private Task<TResult> DispatchQueryOperation<TResult>(
        Func<GameActor, IWorkerExecutionContext, TResult> query,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        TaskCompletionSource<TResult> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        DelegateSessionTask<TResult> task = new(
            SessionId,
            this,
            query,
            completion,
            onFailure: (code, reason) =>
            {
                _ = code;
                _ = completion.TrySetException(new InvalidOperationException(reason));
            });

        if (!TrySubmitToOwner(task))
        {
            _ = completion.TrySetException(new InvalidOperationException(
                $"Owning worker '{CurrentWorkerId}' cannot accept query for session '{SessionId}'."));
        }

        return completion.Task.WaitAsync(cancellationToken);
    }

    private bool TrySubmitToOwner(ISessionWorkerTask task)
    {
        for (int attempt = 0; attempt < MaxEnqueueAttempts; attempt++)
        {
            BattleWorker owner = Volatile.Read(ref _ownerWorker);
            if (owner.TaskWriter.TryEnqueue(task))
            {
                return true;
            }

            if (owner.IsInputCompleted && !owner.IsEvacuating)
            {
                return false;
            }

            if (attempt < 16)
            {
                Thread.Yield();
            }
            else
            {
                Thread.Sleep(1);
            }
        }

        return false;
    }

    private abstract class SessionWorkerTaskBase : ISessionWorkerTask
    {
        protected SessionWorkerTaskBase(SessionId sessionId, int hopCount)
        {
            TargetSessionId = sessionId;
            HopCount = hopCount;
        }

        public SessionId TargetSessionId { get; }

        public int HopCount { get; }

        public void Execute(IWorkerExecutionContext context)
        {
            if (context.Scheduler.TryGetGame(TargetSessionId, out GameActor? actor))
            {
                ExecuteOnActor(actor, context);
                return;
            }

            if (context.TryGetMigrationProxy(TargetSessionId, out GameMigrationProxy? migrationProxy))
            {
                _ = migrationProxy.TryForward(this, context);
                return;
            }

            OnSessionNotFound(context);
        }

        public abstract void Cancel(string reason);

        public abstract ISessionWorkerTask WithIncrementedHop();

        protected abstract void ExecuteOnActor(GameActor actor, IWorkerExecutionContext context);

        protected abstract void OnSessionNotFound(IWorkerExecutionContext context);
    }

    private sealed class DelegateSessionTask<TResult> : SessionWorkerTaskBase
    {
        private readonly BattleSessionExecutionProxy _proxy;
        private readonly Func<GameActor, IWorkerExecutionContext, TResult> _operation;
        private readonly TaskCompletionSource<TResult> _completion;
        private readonly Action<string, string> _onFailure;

        internal DelegateSessionTask(
            SessionId sessionId,
            BattleSessionExecutionProxy proxy,
            Func<GameActor, IWorkerExecutionContext, TResult> operation,
            TaskCompletionSource<TResult> completion,
            Action<string, string> onFailure,
            int hopCount = 0)
            : base(sessionId, hopCount)
        {
            _proxy = proxy;
            _operation = operation;
            _completion = completion;
            _onFailure = onFailure;
        }

        public override void Cancel(string reason)
        {
            _onFailure("Execution.Cancelled", reason);
        }

        public override ISessionWorkerTask WithIncrementedHop()
        {
            return new DelegateSessionTask<TResult>(
                TargetSessionId,
                _proxy,
                _operation,
                _completion,
                _onFailure,
                HopCount + 1);
        }

        protected override void ExecuteOnActor(GameActor actor, IWorkerExecutionContext context)
        {
            _proxy.UpdateLastExecutedThreadId(context.CurrentThreadId);
            TResult result = _operation(actor, context);
            _ = _completion.TrySetResult(result);
        }

        protected override void OnSessionNotFound(IWorkerExecutionContext context)
        {
            _onFailure(
                "Execution.SessionNotFound",
                $"Session '{TargetSessionId}' was not found on worker '{context.WorkerId}'.");
        }
    }

    private sealed class MigrateSessionTask : SessionWorkerTaskBase
    {
        private readonly BattleSessionExecutionProxy _proxy;
        private readonly BattleWorker _targetWorker;
        private readonly TaskCompletionSource<DomainResult<BattleSessionMigratedEvent>> _completion;

        internal MigrateSessionTask(
            SessionId sessionId,
            BattleSessionExecutionProxy proxy,
            BattleWorker targetWorker,
            TaskCompletionSource<DomainResult<BattleSessionMigratedEvent>> completion,
            int hopCount = 0)
            : base(sessionId, hopCount)
        {
            _proxy = proxy;
            _targetWorker = targetWorker;
            _completion = completion;
        }

        public override void Cancel(string reason)
        {
            _ = _completion.TrySetResult(
                DomainResult.Failure<BattleSessionMigratedEvent>("Execution.MigrationCancelled", reason));
        }

        public override ISessionWorkerTask WithIncrementedHop()
        {
            return new MigrateSessionTask(TargetSessionId, _proxy, _targetWorker, _completion, HopCount + 1);
        }

        protected override void ExecuteOnActor(GameActor actor, IWorkerExecutionContext context)
        {
            if (ReferenceEquals(_targetWorker, context.Worker))
            {
                _ = _completion.TrySetResult(DomainResult.Failure<BattleSessionMigratedEvent>(
                    "Execution.AlreadyOnTargetWorker",
                    $"Session '{TargetSessionId}' is already owned by worker '{context.WorkerId}'."));
                return;
            }

            if (_targetWorker.StateKind != WorkerStateKind.Running || _targetWorker.IsInputCompleted)
            {
                _ = _completion.TrySetResult(DomainResult.Failure<BattleSessionMigratedEvent>(
                    "Execution.TargetWorkerNotRunning",
                    $"Target worker '{_targetWorker.WorkerId}' is in state '{_targetWorker.StateKind}' and cannot accept migrations."));
                return;
            }

            _ = context.Scheduler.TryRemoveGame(TargetSessionId, out _);

            long nextGeneration = actor.IncrementGeneration();
            int atTick = actor.Session.CurrentTick;
            int fromThreadId = context.CurrentThreadId;

            context.InstallMigrationProxy(new GameMigrationProxy(
                TargetSessionId,
                _targetWorker,
                nextGeneration,
                () => _proxy.CurrentOwnerWorker));

            AcceptMigratedGameTask acceptTask = new(
                actor,
                fromWorkerId: context.WorkerId,
                fromThreadId,
                atTick,
                nextGeneration,
                _completion);
            context.ForwardNonBlocking(_targetWorker, acceptTask);
        }

        protected override void OnSessionNotFound(IWorkerExecutionContext context)
        {
            _ = _completion.TrySetResult(DomainResult.Failure<BattleSessionMigratedEvent>(
                "Execution.SessionNotFound",
                $"Session '{TargetSessionId}' was not found on worker '{context.WorkerId}'."));
        }
    }

    private sealed class EnqueueActorMessageTask : SessionWorkerTaskBase
    {
        private readonly GameActorMessage _message;

        internal EnqueueActorMessageTask(SessionId sessionId, GameActorMessage message, int hopCount = 0)
            : base(sessionId, hopCount)
        {
            _message = message;
        }

        public override void Cancel(string reason)
        {
        }

        public override ISessionWorkerTask WithIncrementedHop()
        {
            return new EnqueueActorMessageTask(TargetSessionId, _message, HopCount + 1);
        }

        protected override void ExecuteOnActor(GameActor actor, IWorkerExecutionContext context)
        {
            if (actor.MessageWriter.TryEnqueue(_message))
            {
                actor.MarkActivity(context.TimeProvider.GetUtcNow());
                context.Scheduler.NotifyMessageEnqueued(actor);
            }
        }

        protected override void OnSessionNotFound(IWorkerExecutionContext context)
        {
        }
    }
}
