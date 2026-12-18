using SpaceBattle.BattleCore.Abstractions;
using SpaceBattle.BattleCore.Commands;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.Rules.Scoping;

/// <summary>
/// Registers standard course IoC strategies (<c>IoC.Register</c>, <c>Scopes.New</c>, <c>Scopes.Current</c>,
/// <c>Scopes.Current.Set</c>, <c>Adapter</c>, and <c>Commands.Macro</c>) into a root <see cref="ConcurrentRuleScope"/>
/// for a <see cref="ScopedRuleContainer"/> instance (PRAC01, PRAC02, PRAC04, LEC06).
/// </summary>
public static class StandardIoCStrategies
{
    public const string RegisterKey = "IoC.Register";
    public const string ScopesNewKey = "Scopes.New";
    public const string ScopesCurrentKey = "Scopes.Current";
    public const string ScopesCurrentSetKey = "Scopes.Current.Set";
    public const string AdapterKey = "Adapter";
    public const string MacroCommandKey = "Commands.Macro";

    public static void RegisterInto(ConcurrentRuleScope rootScope, ScopedRuleContainer container)
    {
        ArgumentNullException.ThrowIfNull(rootScope);
        ArgumentNullException.ThrowIfNull(container);

        rootScope.Register(RegisterKey, args => CreateRegisterAction(container, args));
        rootScope.Register(ScopesNewKey, args => CreateChildScope(container, args));
        rootScope.Register(ScopesCurrentKey, _ => container.CurrentScope);
        rootScope.Register(ScopesCurrentSetKey, args => CreateSetScopeAction(container, args));
        rootScope.Register(AdapterKey, args => CreateAdapter(container, args));
        rootScope.Register(MacroCommandKey, args => CreateMacroCommand(container, args));
    }

    private static Action CreateRegisterAction(ScopedRuleContainer container, object?[] args)
    {
        if (args.Length != 2
            || args[0] is not string key
            || args[1] is not Func<object?[], object> factory)
        {
            throw new ArgumentException("IoC.Register requires (string key, Func<object?[], object> factory).");
        }

        return () =>
        {
            if (container.CurrentScope is not IMutableRuleScope mutableScope)
            {
                throw new InvalidOperationException(
                    $"Current scope '{container.CurrentScope.Name}' is read-only and does not accept IoC.Register.");
            }

            mutableScope.Register(key, factory);
        };
    }

    private static DictionaryRuleScope CreateChildScope(ScopedRuleContainer container, object?[] args)
    {
        if (args.Length < 1 || args[0] is not string scopeName)
        {
            throw new ArgumentException("Scopes.New requires (string scopeName [, IRuleScope parent]).");
        }

        IRuleScope parent = args.Length >= 2 && args[1] is IRuleScope explicitParent
            ? explicitParent
            : container.CurrentScope;

        return new DictionaryRuleScope(scopeName, parent);
    }

    private static Action CreateSetScopeAction(ScopedRuleContainer container, object?[] args)
    {
        if (args.Length != 1 || args[0] is not IRuleScope targetScope)
        {
            throw new ArgumentException("Scopes.Current.Set requires (IRuleScope targetScope).");
        }

        return () => _ = container.SetCurrentScope(targetScope);
    }

    private static object CreateAdapter(ScopedRuleContainer container, object?[] args)
    {
        if (args.Length != 2
            || args[0] is not Type interfaceType
            || args[1] is null)
        {
            throw new ArgumentException("Adapter requires (Type interfaceType, object target).");
        }

        return DynamicAdapterGenerator.Create(interfaceType, container, args[1]!);
    }

    private static MacroBattleCommand CreateMacroCommand(ScopedRuleContainer container, object?[] args)
    {
        if (args.Length != 2
            || args[0] is not ShipId shipId
            || args[1] is not IReadOnlyList<string> commandKeys)
        {
            throw new ArgumentException("Commands.Macro requires (ShipId shipId, IReadOnlyList<string> commandKeys).");
        }

        List<IBattleCommand> resolvedCommands = new(commandKeys.Count);
        for (int index = 0; index < commandKeys.Count; index++)
        {
            string commandKey = commandKeys[index];
            DomainResult<IBattleCommand> resolved = container.Resolve<IBattleCommand>(commandKey, shipId);
            if (resolved.IsFailure)
            {
                throw new InvalidOperationException(
                    $"Could not resolve macro step '{commandKey}': {resolved.Error.Code} – {resolved.Error.Message}");
            }

            resolvedCommands.Add(resolved.Value);
        }

        DomainResult<MacroBattleCommand> macroResult = MacroBattleCommand.Create(shipId, resolvedCommands);
        if (macroResult.IsFailure)
        {
            throw new InvalidOperationException(
                $"Could not build MacroBattleCommand: {macroResult.Error.Code} – {macroResult.Error.Message}");
        }

        return macroResult.Value;
    }
}
