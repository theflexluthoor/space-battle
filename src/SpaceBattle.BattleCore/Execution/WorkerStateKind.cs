namespace SpaceBattle.BattleCore.Execution;

/// <summary>
/// Observable lifecycle state kind of a <see cref="BattleWorker"/> thread loop.
/// </summary>
public enum WorkerStateKind
{
    Running = 1,
    MovingTo = 2,
    SoftStopping = 3,
    HardStopping = 4,
    Stopped = 5,
}
