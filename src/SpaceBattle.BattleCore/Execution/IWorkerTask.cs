using System.Diagnostics.CodeAnalysis;

using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.BattleCore.Execution;

/// <summary>
/// Narrow command unit executed on a <see cref="BattleWorker"/> thread.
/// </summary>
public interface IWorkerTask
{
    void Execute(IWorkerExecutionContext context);

    void Cancel(string reason);
}

/// <summary>
/// Session-scoped worker task supporting hop-bounded forwarding during live session migration (ISP).
/// </summary>
public interface ISessionWorkerTask : IWorkerTask
{
    SessionId TargetSessionId { get; }

    int HopCount { get; }

    ISessionWorkerTask WithIncrementedHop();
}

/// <summary>
/// Narrow execution context exposed exclusively on the owning <see cref="BattleWorker"/> thread.
/// </summary>
public interface IWorkerExecutionContext
{
    BattleWorker Worker { get; }

    string WorkerId { get; }

    int CurrentThreadId { get; }

    TimeProvider TimeProvider { get; }

    WorkerScheduler Scheduler { get; }

    WorkerOptions Options { get; }

    bool TryGetMigrationProxy(SessionId sessionId, [NotNullWhen(true)] out GameMigrationProxy? proxy);

    void InstallMigrationProxy(GameMigrationProxy proxy);

    void RemoveMigrationProxy(SessionId sessionId);

    void RequestStateTransition(IWorkerState nextState);

    void SuspendGameScheduling();

    void ResumeGameScheduling();

    void ForwardNonBlocking(BattleWorker targetWorker, IWorkerTask task);
}
