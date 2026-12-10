using SpaceBattle.BattleCore.Abstractions;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.Rules.Scoping;

/// <summary>
/// Decorator command transparently switching the active <see cref="IRuleScope"/> on the current thread
/// before executing the wrapped command and always restoring the previous scope in a finally block (PRAC04).
/// </summary>
public sealed class ScopedBattleCommand : IBattleCommand
{
    private readonly IBattleCommand _innerCommand;
    private readonly ScopedRuleContainer _container;
    private readonly IRuleScope _targetScope;

    public ScopedBattleCommand(
        IBattleCommand innerCommand,
        ScopedRuleContainer container,
        IRuleScope targetScope)
    {
        ArgumentNullException.ThrowIfNull(innerCommand);
        ArgumentNullException.ThrowIfNull(container);
        ArgumentNullException.ThrowIfNull(targetScope);

        _innerCommand = innerCommand;
        _container = container;
        _targetScope = targetScope;
    }

    public ShipId ShipId => _innerCommand.ShipId;

    public string CommandType => _innerCommand.CommandType;

    public DomainResult Execute(IBattleCommandContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        IRuleScope previousScope = _container.SetCurrentScope(_targetScope);
        try
        {
            return _innerCommand.Execute(context);
        }
        finally
        {
            _ = _container.SetCurrentScope(previousScope);
        }
    }
}
