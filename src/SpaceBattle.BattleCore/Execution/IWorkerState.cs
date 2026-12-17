namespace SpaceBattle.BattleCore.Execution;

/// <summary>
/// Polymorphic State Pattern contract for the <see cref="BattleWorker"/> execution loop (LEC05, PRAC05).
/// Returning <see langword="null"/> terminates the worker loop without switches over lifecycle states.
/// </summary>
public interface IWorkerState
{
    WorkerStateKind Kind { get; }

    IWorkerState? ProcessIteration(BattleWorker worker);
}
