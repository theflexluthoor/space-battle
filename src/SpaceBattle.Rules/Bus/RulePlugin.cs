using SpaceBattle.BattleCore.Extensions;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.Rules.Bus;

/// <summary>
/// Composable implementation of <see cref="IRulePlugin"/> pairing canonical metadata with
/// an optional <see cref="IBattleActionInterceptor"/> and/or <see cref="ITickPhaseHook"/>.
/// </summary>
public sealed class RulePlugin : IRulePlugin
{
    private RulePlugin(
        RuleId id,
        int priority,
        IBattleActionInterceptor? actionInterceptor,
        ITickPhaseHook? tickPhaseHook)
    {
        Id = id;
        Priority = priority;
        ActionInterceptor = actionInterceptor;
        TickPhaseHook = tickPhaseHook;
    }

    public RuleId Id { get; }

    public int Priority { get; }

    public IBattleActionInterceptor? ActionInterceptor { get; }

    public ITickPhaseHook? TickPhaseHook { get; }

    public static DomainResult<RulePlugin> Create(
        RuleId id,
        int priority,
        IBattleActionInterceptor? actionInterceptor = null,
        ITickPhaseHook? tickPhaseHook = null)
    {
        if (id.IsEmpty)
        {
            return DomainResult.Failure<RulePlugin>("RulePlugin.EmptyId", "Rule plugin identifier cannot be empty.");
        }

        if (actionInterceptor is null && tickPhaseHook is null)
        {
            return DomainResult.Failure<RulePlugin>(
                "RulePlugin.NoBehavior",
                "Rule plugin must provide at least an ActionInterceptor or a TickPhaseHook.");
        }

        return DomainResult.Success(new RulePlugin(id, priority, actionInterceptor, tickPhaseHook));
    }
}
