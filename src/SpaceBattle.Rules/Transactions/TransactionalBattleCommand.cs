using SpaceBattle.BattleCore.Abstractions;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.Rules.Transactions;

/// <summary>
/// Decorator <see cref="IBattleCommand"/> executing an inner command (such as a multi-step macro-command)
/// atomically inside a local 2PC <see cref="TransactionalStateStore{TValue}"/> transaction (PRAC04).
/// </summary>
/// <typeparam name="TValue">Type of transactional state values managed by the store.</typeparam>
public sealed class TransactionalBattleCommand<TValue> : IBattleCommand
{
    private readonly IBattleCommand _innerCommand;
    private readonly TransactionalStateStore<TValue> _stateStore;

    public TransactionalBattleCommand(
        IBattleCommand innerCommand,
        TransactionalStateStore<TValue> stateStore)
    {
        ArgumentNullException.ThrowIfNull(innerCommand);
        ArgumentNullException.ThrowIfNull(stateStore);

        _innerCommand = innerCommand;
        _stateStore = stateStore;
    }

    public ShipId ShipId => _innerCommand.ShipId;

    public string CommandType => _innerCommand.CommandType;

    public DomainResult Execute(IBattleCommandContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return _stateStore.ExecuteAtomic(() => _innerCommand.Execute(context));
    }
}
