namespace SpaceBattle.BattleCore.Execution;

/// <summary>
/// Polymorphic worker thread loop states (<c>Running</c>, <c>MoveTo</c>, <c>SoftStop</c>, <c>HardStop</c>).
/// Returning <see langword="null"/> from <see cref="IWorkerState.ProcessIteration"/> transitions the worker to <c>Stopped</c> (LEC05).
/// </summary>
public static class WorkerStates
{
    public static IWorkerState CreateRunning()
    {
        return RunningWorkerState.Create();
    }

    public static IWorkerState CreateMoveTo(BattleWorker targetWorker)
    {
        ArgumentNullException.ThrowIfNull(targetWorker);
        return new MoveToWorkerState(targetWorker);
    }

    public static IWorkerState CreateSoftStop(BattleWorker? evacuationTarget = null)
    {
        return new SoftStopWorkerState(evacuationTarget);
    }

    public static IWorkerState CreateHardStop()
    {
        return HardStopWorkerState.Create();
    }

    private sealed class RunningWorkerState : IWorkerState
    {
        private static readonly RunningWorkerState Cached = new();

        public WorkerStateKind Kind => WorkerStateKind.Running;

        internal static RunningWorkerState Create()
        {
            return Cached;
        }

        public IWorkerState? ProcessIteration(BattleWorker worker)
        {
            bool flushedAny = worker.FlushOutboundRelays();

            _ = worker.DequeueAndExecuteBatch(allowIdleWait: !worker.HasScheduledWork);
            IWorkerState? transition = worker.ConsumePendingStateTransition();
            if (transition is not null)
            {
                return transition;
            }

            if (!worker.IsGameSchedulingSuspended)
            {
                _ = worker.RunSchedulerQuantumAndSweepOrphans();
            }

            if (worker.HasOutboundRelays && !flushedAny)
            {
                Thread.Yield();
            }

            return this;
        }
    }

    private sealed class MoveToWorkerState : IWorkerState
    {
        private readonly BattleWorker _targetWorker;

        internal MoveToWorkerState(BattleWorker targetWorker)
        {
            _targetWorker = targetWorker;
        }

        public WorkerStateKind Kind => WorkerStateKind.MovingTo;

        public IWorkerState? ProcessIteration(BattleWorker worker)
        {
            if (worker.Scheduler.TotalGameCount > 0)
            {
                worker.EvacuateAllGames(_targetWorker);
            }

            bool flushedAny = worker.FlushOutboundRelays();

            _ = worker.DequeueAndRedirectBatch(_targetWorker, allowIdleWait: !worker.HasOutboundRelays);
            IWorkerState? transition = worker.ConsumePendingStateTransition();
            if (transition is not null)
            {
                return transition;
            }

            if (worker.HasOutboundRelays && !flushedAny)
            {
                Thread.Yield();
            }

            return this;
        }
    }

    private sealed class SoftStopWorkerState : IWorkerState
    {
        private readonly BattleWorker? _evacuationTarget;

        internal SoftStopWorkerState(BattleWorker? evacuationTarget)
        {
            _evacuationTarget = evacuationTarget;
        }

        public WorkerStateKind Kind => WorkerStateKind.SoftStopping;

        public IWorkerState? ProcessIteration(BattleWorker worker)
        {
            worker.CompleteInputMailbox();

            int dequeued = worker.DequeueAndExecuteBatch(allowIdleWait: false);
            if (_evacuationTarget is not null && worker.Scheduler.TotalGameCount > 0)
            {
                worker.EvacuateAllGames(_evacuationTarget);
            }

            bool flushedAny = worker.FlushOutboundRelays();
            bool ranQuantum = !worker.IsGameSchedulingSuspended && worker.RunSchedulerQuantumAndSweepOrphans();

            if (!worker.HasRemainingSoftStopWork)
            {
                return null;
            }

            if (dequeued == 0 && !flushedAny && !ranQuantum)
            {
                Thread.Yield();
            }

            return this;
        }
    }

    private sealed class HardStopWorkerState : IWorkerState
    {
        private static readonly HardStopWorkerState Cached = new();

        public WorkerStateKind Kind => WorkerStateKind.HardStopping;

        internal static HardStopWorkerState Create()
        {
            return Cached;
        }

        public IWorkerState? ProcessIteration(BattleWorker worker)
        {
            worker.CompleteInputMailbox();
            worker.CancelRemainingTasks("Worker hard-stopped.");
            return null;
        }
    }
}
