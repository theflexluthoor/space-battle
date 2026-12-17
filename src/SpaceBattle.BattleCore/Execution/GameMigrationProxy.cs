using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.BattleCore.Execution;

/// <summary>
/// Temporary forwarding proxy left on the source <see cref="BattleWorker"/> after a session migrates away.
/// Protects against deadlock and livelock via non-blocking relay forwarding, path-compressed owner lookup,
/// and a strict <see cref="WorkerOptions.MaxForwardingHops"/> ceiling.
/// </summary>
public sealed class GameMigrationProxy
{
    private readonly Func<BattleWorker>? _authoritativeOwnerResolver;

    public GameMigrationProxy(
        SessionId sessionId,
        BattleWorker targetWorker,
        long generation,
        Func<BattleWorker>? authoritativeOwnerResolver = null)
    {
        if (sessionId.IsEmpty)
        {
            throw new ArgumentException("SessionId cannot be empty.", nameof(sessionId));
        }

        ArgumentNullException.ThrowIfNull(targetWorker);

        if (generation < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(generation), generation, "Generation must be at least 1.");
        }

        SessionId = sessionId;
        TargetWorker = targetWorker;
        Generation = generation;
        _authoritativeOwnerResolver = authoritativeOwnerResolver;
    }

    public SessionId SessionId { get; }

    public BattleWorker TargetWorker { get; }

    public long Generation { get; }

    public bool TryForward(ISessionWorkerTask task, IWorkerExecutionContext sourceContext)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(sourceContext);

        if (task.HopCount >= sourceContext.Options.MaxForwardingHops)
        {
            task.Cancel(
                $"Forwarding hop limit ({sourceContext.Options.MaxForwardingHops}) exceeded for session '{SessionId}'.");
            return false;
        }

        BattleWorker destination = ResolveDestination(sourceContext.Worker);
        sourceContext.ForwardNonBlocking(destination, task.WithIncrementedHop());
        return true;
    }

    private BattleWorker ResolveDestination(BattleWorker currentWorker)
    {
        if (_authoritativeOwnerResolver is null)
        {
            return TargetWorker;
        }

        BattleWorker authoritative = _authoritativeOwnerResolver();
        return ReferenceEquals(authoritative, currentWorker) ? TargetWorker : authoritative;
    }
}
