using SpaceBattle.BattleCore.Abstractions;

namespace SpaceBattle.BattleCore.Execution;

/// <summary>
/// Single-threaded <see cref="IBotCommandSource"/> adapter backed by <see cref="SingleThreadMailbox{TMessage}"/>.
/// Drains externally submitted fleet commands on each tick and optionally delegates to a fallback bot when idle.
/// </summary>
public sealed class QueuedBotCommandSource : IBotCommandSource
{
    private readonly SingleThreadMailbox<IBattleCommand> _commandQueue;
    private readonly IBotCommandSource? _fallbackSource;

    public QueuedBotCommandSource(IBotCommandSource? fallbackSource = null, int queueCapacity = int.MaxValue)
    {
        _fallbackSource = fallbackSource;
        _commandQueue = new SingleThreadMailbox<IBattleCommand>(queueCapacity);
    }

    public int PendingCommandCount => _commandQueue.Count;

    public bool TryEnqueueCommand(IBattleCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        return _commandQueue.TryEnqueue(command);
    }

    public IReadOnlyList<IBattleCommand> GetCommands(BotDecisionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (_commandQueue.Count > 0)
        {
            return _commandQueue.DrainAll();
        }

        return _fallbackSource is not null
            ? _fallbackSource.GetCommands(context)
            : Array.AsReadOnly(Array.Empty<IBattleCommand>());
    }

    public IReadOnlyList<IBattleCommand> CapturePendingCommands()
    {
        return _commandQueue.Snapshot();
    }
}
