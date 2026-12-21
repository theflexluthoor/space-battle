using SpaceBattle.BattleCore.Abstractions;
using SpaceBattle.BattleCore.Commands;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.Rules.Commands;

/// <summary>
/// Bridge pattern wrapper over <see cref="IBattleCommand"/> allowing transparent O(1) replacement
/// or cancellation via <see cref="NullBattleCommand"/> without scanning command queues (PRAC03, PRAC06).
/// </summary>
public sealed class BridgeBattleCommand : IBattleCommand
{
    private static readonly Lock LinkGraphLock = new();
    private IBattleCommand _innerCommand;

    private BridgeBattleCommand(IBattleCommand initialCommand)
    {
        ShipId = initialCommand.ShipId;
        _innerCommand = initialCommand;
    }

    public ShipId ShipId { get; }

    public string CommandType => Volatile.Read(ref _innerCommand).CommandType;

    public bool IsStopped => Volatile.Read(ref _innerCommand) is NullBattleCommand;

    public IBattleCommand CurrentCommand => Volatile.Read(ref _innerCommand);

    public static DomainResult<BridgeBattleCommand> Create(IBattleCommand initialCommand)
    {
        if (initialCommand is null)
        {
            return DomainResult.Failure<BridgeBattleCommand>(
                "BridgeCommand.NullCommand",
                "Initial inner command cannot be null.");
        }

        if (initialCommand.ShipId.IsEmpty)
        {
            return DomainResult.Failure<BridgeBattleCommand>(
                "BridgeCommand.EmptyShipId",
                "Initial inner command must target a non-empty ShipId.");
        }

        return DomainResult.Success(new BridgeBattleCommand(initialCommand));
    }

    public DomainResult ReplaceWith(IBattleCommand nextCommand)
    {
        if (nextCommand is null)
        {
            return DomainResult.Failure(
                "BridgeCommand.NullCommand",
                "Replacement command cannot be null.");
        }

        if (nextCommand.ShipId != ShipId)
        {
            return DomainResult.Failure(
                "BridgeCommand.MismatchedShipId",
                $"Replacement command targets ship '{nextCommand.ShipId}', expected '{ShipId}'.");
        }

        using (LinkGraphLock.EnterScope())
        {
            for (IBattleCommand? cursor = nextCommand; cursor is BridgeBattleCommand nested; cursor = Volatile.Read(ref nested._innerCommand))
            {
                if (ReferenceEquals(nested, this))
                {
                    return DomainResult.Failure(
                        "BridgeCommand.CyclicReference",
                        "Replacement command would create a cyclic BridgeBattleCommand reference.");
                }
            }

            Volatile.Write(ref _innerCommand, nextCommand);
        }

        return DomainResult.Success();
    }

    public void Stop()
    {
        Volatile.Write(ref _innerCommand, NullBattleCommand.Create(ShipId).Value);
    }

    public DomainResult Execute(IBattleCommandContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return Volatile.Read(ref _innerCommand).Execute(context);
    }
}
