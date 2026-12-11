using SpaceBattle.BattleCore.Extensions;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;
using SpaceBattle.Rules.Bus;

namespace SpaceBattle.Rules.Resources;

/// <summary>
/// Rule plugin attaching ship fuel consumption enforcement for movement and rotation to <see cref="RuleBus"/>
/// (Flows 4.1, 4.2, 4.7; OCP + ISP).
/// </summary>
public sealed class FuelRulePlugin : IRulePlugin
{
    public const int DefaultPriority = 10;

    public static readonly RuleId DefaultRuleId = RuleId.Create("rules.fuel");

    private FuelRulePlugin(
        RuleId id,
        int priority,
        IShipFuelRegistry registry,
        FuelConsumptionConfig configuration,
        FuelConsumptionInterceptor interceptor)
    {
        Id = id;
        Priority = priority;
        Registry = registry;
        Configuration = configuration;
        Interceptor = interceptor;
    }

    public RuleId Id { get; }

    public int Priority { get; }

    public IShipFuelRegistry Registry { get; }

    public FuelConsumptionConfig Configuration { get; }

    public FuelConsumptionInterceptor Interceptor { get; }

    public IBattleActionInterceptor ActionInterceptor => Interceptor;

    public ITickPhaseHook? TickPhaseHook => null;

    public static DomainResult<FuelRulePlugin> Create(
        IShipFuelRegistry registry,
        FuelConsumptionConfig configuration,
        RuleId? ruleId = null,
        int priority = DefaultPriority)
    {
        ArgumentNullException.ThrowIfNull(registry);

        if (!configuration.IsInitialized)
        {
            return DomainResult.Failure<FuelRulePlugin>(
                "FuelRulePlugin.UninitializedConfig",
                "FuelConsumptionConfig must be initialized.");
        }

        if (ruleId is { IsEmpty: true })
        {
            return DomainResult.Failure<FuelRulePlugin>(
                "FuelRulePlugin.EmptyRuleId",
                "RuleId cannot be empty when specified.");
        }

        RuleId resolvedRuleId = ruleId ?? DefaultRuleId;
        IFuelActionCostPolicy[] policies =
        [
            new MoveFuelActionPolicy(configuration.MoveCost),
            new RotateFuelActionPolicy(configuration.RotateCostPerStep),
        ];

        FuelConsumptionInterceptor interceptor = new(registry, policies, resolvedRuleId);
        return DomainResult.Success(new FuelRulePlugin(resolvedRuleId, priority, registry, configuration, interceptor));
    }
}
