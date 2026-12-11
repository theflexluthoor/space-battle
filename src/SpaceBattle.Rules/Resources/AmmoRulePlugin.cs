using SpaceBattle.BattleCore.Extensions;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;
using SpaceBattle.Rules.Bus;

namespace SpaceBattle.Rules.Resources;

/// <summary>
/// Rule plugin attaching ship missile ammunition enforcement to <see cref="RuleBus"/>
/// (Flows 4.3, 4.7; OCP + ISP).
/// </summary>
public sealed class AmmoRulePlugin : IRulePlugin
{
    public const int DefaultPriority = 20;

    public static readonly RuleId DefaultRuleId = RuleId.Create("rules.ammo");

    private AmmoRulePlugin(
        RuleId id,
        int priority,
        IShipAmmoRegistry registry,
        AmmoConsumptionInterceptor interceptor)
    {
        Id = id;
        Priority = priority;
        Registry = registry;
        Interceptor = interceptor;
    }

    public RuleId Id { get; }

    public int Priority { get; }

    public IShipAmmoRegistry Registry { get; }

    public AmmoConsumptionInterceptor Interceptor { get; }

    public IBattleActionInterceptor ActionInterceptor => Interceptor;

    public ITickPhaseHook? TickPhaseHook => null;

    public static DomainResult<AmmoRulePlugin> Create(
        IShipAmmoRegistry registry,
        RuleId? ruleId = null,
        int priority = DefaultPriority)
    {
        ArgumentNullException.ThrowIfNull(registry);

        if (ruleId is { IsEmpty: true })
        {
            return DomainResult.Failure<AmmoRulePlugin>(
                "AmmoRulePlugin.EmptyRuleId",
                "RuleId cannot be empty when specified.");
        }

        RuleId resolvedRuleId = ruleId ?? DefaultRuleId;
        AmmoConsumptionInterceptor interceptor = new(registry, resolvedRuleId);
        return DomainResult.Success(new AmmoRulePlugin(resolvedRuleId, priority, registry, interceptor));
    }
}
