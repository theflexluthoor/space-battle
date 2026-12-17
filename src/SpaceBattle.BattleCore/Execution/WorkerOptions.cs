using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Execution;

/// <summary>
/// Immutable configuration controlling <see cref="BattleWorker"/> batching, quanta, forwarding bounds, and timeouts.
/// </summary>
public sealed record WorkerOptions
{
    public const int DefaultInputQueueCapacity = 4096;

    public const int DefaultMaxInputBatchSize = 16;

    public const int DefaultMaxMessagesPerGameQuantum = 4;

    public const int DefaultMaxForwardingHops = 8;

    private WorkerOptions(
        int inputQueueCapacity,
        int maxInputBatchSize,
        int maxMessagesPerGameQuantum,
        int maxForwardingHops,
        TimeSpan idleWaitTimeout,
        TimeSpan orphanIdleTimeout)
    {
        InputQueueCapacity = inputQueueCapacity;
        MaxInputBatchSize = maxInputBatchSize;
        MaxMessagesPerGameQuantum = maxMessagesPerGameQuantum;
        MaxForwardingHops = maxForwardingHops;
        IdleWaitTimeout = idleWaitTimeout;
        OrphanIdleTimeout = orphanIdleTimeout;
    }

    public static WorkerOptions Default => new(
        DefaultInputQueueCapacity,
        DefaultMaxInputBatchSize,
        DefaultMaxMessagesPerGameQuantum,
        DefaultMaxForwardingHops,
        TimeSpan.FromMilliseconds(5),
        TimeSpan.FromMinutes(5));

    public int InputQueueCapacity { get; }

    public int MaxInputBatchSize { get; }

    public int MaxMessagesPerGameQuantum { get; }

    public int MaxForwardingHops { get; }

    public TimeSpan IdleWaitTimeout { get; }

    public TimeSpan OrphanIdleTimeout { get; }

    public static DomainResult<WorkerOptions> Create(
        int inputQueueCapacity,
        int maxInputBatchSize,
        int maxMessagesPerGameQuantum,
        int maxForwardingHops,
        TimeSpan idleWaitTimeout,
        TimeSpan orphanIdleTimeout)
    {
        if (inputQueueCapacity <= 0)
        {
            return DomainResult.Failure<WorkerOptions>(
                "WorkerOptions.InvalidInputQueueCapacity",
                "InputQueueCapacity must be strictly positive.");
        }

        if (maxInputBatchSize <= 0)
        {
            return DomainResult.Failure<WorkerOptions>(
                "WorkerOptions.InvalidMaxInputBatchSize",
                "MaxInputBatchSize must be strictly positive.");
        }

        if (maxMessagesPerGameQuantum <= 0)
        {
            return DomainResult.Failure<WorkerOptions>(
                "WorkerOptions.InvalidMaxMessagesPerGameQuantum",
                "MaxMessagesPerGameQuantum must be strictly positive.");
        }

        if (maxForwardingHops <= 0)
        {
            return DomainResult.Failure<WorkerOptions>(
                "WorkerOptions.InvalidMaxForwardingHops",
                "MaxForwardingHops must be strictly positive.");
        }

        if (idleWaitTimeout <= TimeSpan.Zero)
        {
            return DomainResult.Failure<WorkerOptions>(
                "WorkerOptions.InvalidIdleWaitTimeout",
                "IdleWaitTimeout must be strictly positive.");
        }

        if (orphanIdleTimeout <= TimeSpan.Zero)
        {
            return DomainResult.Failure<WorkerOptions>(
                "WorkerOptions.InvalidOrphanIdleTimeout",
                "OrphanIdleTimeout must be strictly positive.");
        }

        return DomainResult.Success(new WorkerOptions(
            inputQueueCapacity,
            maxInputBatchSize,
            maxMessagesPerGameQuantum,
            maxForwardingHops,
            idleWaitTimeout,
            orphanIdleTimeout));
    }
}
