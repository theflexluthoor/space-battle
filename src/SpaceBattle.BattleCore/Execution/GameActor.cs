using SpaceBattle.BattleCore.Abstractions;
using SpaceBattle.BattleCore.Session;
using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Execution;

/// <summary>
/// Thread-confined actor wrapper owning a single-threaded <see cref="BattleSession"/>, its fleet command queues,
/// and its plain <see cref="SingleThreadMailbox{TMessage}"/> of pending game messages (LEC04, LEC05).
/// </summary>
public sealed class GameActor : IGameActorMessageTarget
{
    private readonly Dictionary<FleetId, QueuedBotCommandSource> _fleetCommandSources;
    private readonly SingleThreadMailbox<GameActorMessage> _messageMailbox;
    private readonly List<ExecutedTickCommands> _executedCommands = [];
    private readonly List<QueuedFleetCommand> _pendingFleetCommands = [];
    private readonly List<IDomainEvent> _migrationEvents = [];
    private int _isClosed;

    public GameActor(
        BattleSession session,
        IReadOnlyDictionary<FleetId, QueuedBotCommandSource> fleetCommandSources,
        DateTimeOffset createdAtUtc,
        int messageQueueCapacity = int.MaxValue)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(fleetCommandSources);

        if (createdAtUtc == default)
        {
            throw new ArgumentException("CreatedAtUtc cannot be default.", nameof(createdAtUtc));
        }

        _fleetCommandSources = new Dictionary<FleetId, QueuedBotCommandSource>(fleetCommandSources.Count);
        foreach (KeyValuePair<FleetId, QueuedBotCommandSource> pair in fleetCommandSources)
        {
            if (pair.Key.IsEmpty)
            {
                throw new ArgumentException("FleetCommandSources cannot contain an empty FleetId.", nameof(fleetCommandSources));
            }

            if (pair.Value is null)
            {
                throw new ArgumentException("FleetCommandSources cannot contain null command sources.", nameof(fleetCommandSources));
            }

            _fleetCommandSources.Add(pair.Key, pair.Value);
        }

        Session = session;
        _messageMailbox = new SingleThreadMailbox<GameActorMessage>(messageQueueCapacity);
        LastActivityUtc = createdAtUtc.ToUniversalTime();
    }

    public SessionId SessionId => Session.Id;

    public BattleSession Session { get; }

    public IMessageQueueWriter<GameActorMessage> MessageWriter => _messageMailbox;

    public IMessageQueueReader<GameActorMessage> MessageReader => _messageMailbox;

    public bool HasPendingMessages => _messageMailbox.Count > 0;

    public long Generation { get; private set; }

    public int LastExecutedThreadId { get; private set; }

    public DateTimeOffset LastActivityUtc { get; private set; }

    public bool IsClosed => Volatile.Read(ref _isClosed) != 0;

    public int RejectedStaleGenerationCount { get; private set; }

    internal Action<BattleWorker, long, int>? OwnerUpdatedCallback { get; set; }

    public DomainResult EnqueueFleetCommand(
        FleetId fleetId,
        IBattleCommand command,
        int? expectedTickGeneration = null)
    {
        if (fleetId.IsEmpty)
        {
            return DomainResult.Failure("GameActor.EmptyFleetId", "FleetId cannot be empty.");
        }

        if (command is null)
        {
            return DomainResult.Failure("GameActor.NullCommand", "Command cannot be null.");
        }

        DomainResult serializable = BattleCommandSerialization.ValidateSerializable(command);
        if (serializable.IsFailure)
        {
            return serializable;
        }

        if (IsClosed)
        {
            return DomainResult.Failure("GameActor.Closed", $"Game '{SessionId}' is closed.");
        }

        if (expectedTickGeneration is { } generation && generation < Session.CurrentTick)
        {
            RejectedStaleGenerationCount++;
            return DomainResult.Failure(
                "GameActor.StaleTickGeneration",
                $"Command tick generation {generation} is stale relative to current tick {Session.CurrentTick}.");
        }

        if (!_fleetCommandSources.TryGetValue(fleetId, out QueuedBotCommandSource? source))
        {
            return DomainResult.Failure(
                "GameActor.UnknownFleet",
                $"Fleet '{fleetId}' does not participate in session '{SessionId}'.");
        }

        if (!source.TryEnqueueCommand(command))
        {
            return DomainResult.Failure(
                "GameActor.FleetCommandQueueFull",
                $"Command queue for fleet '{fleetId}' is full.");
        }

        _pendingFleetCommands.Add(new QueuedFleetCommand(fleetId, command));
        return DomainResult.Success();
    }

    public DomainResult<TickExecutionReport> StepSingleTick()
    {
        if (IsClosed)
        {
            return DomainResult.Failure<TickExecutionReport>(
                "GameActor.Closed",
                $"Game '{SessionId}' is closed.");
        }

        LastExecutedThreadId = Environment.CurrentManagedThreadId;

        QueuedFleetCommand[] commandsForTick = _pendingFleetCommands.Count > 0
            ? _pendingFleetCommands.ToArray()
            : [];

        DomainResult<TickExecutionReport> report = Session.StepTick();
        if (report.IsSuccess && commandsForTick.Length > 0)
        {
            _executedCommands.Add(new ExecutedTickCommands(Session.CurrentTick, commandsForTick));
            _pendingFleetCommands.Clear();
        }

        return report;
    }

    public int ProcessMessageQuantum(int maxMessages, DateTimeOffset nowUtc)
    {
        if (maxMessages <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxMessages), maxMessages, "MaxMessages must be strictly positive.");
        }

        int processed = 0;
        while (processed < maxMessages && _messageMailbox.TryDequeue(out GameActorMessage? message))
        {
            message.Apply(this);
            processed++;
        }

        if (processed > 0)
        {
            LastActivityUtc = nowUtc.ToUniversalTime();
            LastExecutedThreadId = Environment.CurrentManagedThreadId;
        }

        return processed;
    }

    public GameExecutionSnapshot CaptureSnapshot(string workerId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workerId);

        return new GameExecutionSnapshot(
            SessionId,
            workerId,
            Session.CurrentTick,
            Generation,
            Session.Config,
            Session.CaptureRadarSnapshot(),
            Array.AsReadOnly(_executedCommands.ToArray()),
            _messageMailbox.Snapshot(),
            Array.AsReadOnly(_pendingFleetCommands.ToArray()));
    }

    public void RecordMigrationEvent(BattleSessionMigratedEvent migratedEvent)
    {
        ArgumentNullException.ThrowIfNull(migratedEvent);
        _migrationEvents.Add(migratedEvent);
    }

    public IReadOnlyList<IDomainEvent> DrainMigrationEvents()
    {
        if (_migrationEvents.Count == 0)
        {
            return Array.AsReadOnly(Array.Empty<IDomainEvent>());
        }

        IDomainEvent[] drained = _migrationEvents.ToArray();
        _migrationEvents.Clear();
        return Array.AsReadOnly(drained);
    }

    internal long IncrementGeneration()
    {
        Generation++;
        return Generation;
    }

    internal void RestoreMetadata(long generation, IReadOnlyList<ExecutedTickCommands> executedCommands)
    {
        Generation = generation;
        _executedCommands.Clear();
        _executedCommands.AddRange(executedCommands);
    }

    internal void MarkActivity(DateTimeOffset nowUtc)
    {
        LastActivityUtc = nowUtc.ToUniversalTime();
        LastExecutedThreadId = Environment.CurrentManagedThreadId;
    }

    internal void MarkClosed()
    {
        Volatile.Write(ref _isClosed, 1);
    }

    void IGameActorMessageTarget.ApplyFleetCommand(FleetId fleetId, IBattleCommand command, int? expectedTickGeneration)
    {
        _ = EnqueueFleetCommand(fleetId, command, expectedTickGeneration);
    }

    void IGameActorMessageTarget.ApplyAdvanceTicks(int tickCount)
    {
        for (int index = 0; index < tickCount; index++)
        {
            if (StepSingleTick().IsFailure)
            {
                break;
            }
        }
    }
}
