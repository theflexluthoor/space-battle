using SpaceBattle.BattleCore.Extensions;
using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.Rules.Resources;

/// <summary>
/// Two-phase action interceptor enforcing ship fuel reserves prior to movement/rotation mutation
/// and committing consumption only after core action confirmation (Flows 4.1, 4.2; OCP + Guard).
/// </summary>
public sealed class FuelConsumptionInterceptor : IBattleActionInterceptor
{
    private readonly IShipFuelRegistry _registry;
    private readonly Dictionary<string, IFuelActionCostPolicy> _policiesByActionType;
    private readonly RuleId? _ruleId;

    public FuelConsumptionInterceptor(
        IShipFuelRegistry registry,
        IEnumerable<IFuelActionCostPolicy> actionPolicies,
        RuleId? ruleId = null)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(actionPolicies);

        if (ruleId is { IsEmpty: true })
        {
            throw new ArgumentException("RuleId cannot be empty when specified.", nameof(ruleId));
        }

        Dictionary<string, IFuelActionCostPolicy> policies = new(StringComparer.Ordinal);
        foreach (IFuelActionCostPolicy policy in actionPolicies)
        {
            ArgumentNullException.ThrowIfNull(policy);

            if (!policies.TryAdd(policy.ActionType, policy))
            {
                throw new ArgumentException(
                    $"Duplicate fuel action policy registered for action '{policy.ActionType}'.",
                    nameof(actionPolicies));
            }
        }

        _registry = registry;
        _policiesByActionType = policies;
        _ruleId = ruleId;
    }

    public ActionInterceptionDecision BeforeAction(BattleActionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (!_policiesByActionType.TryGetValue(context.ActionType, out IFuelActionCostPolicy? policy))
        {
            return ActionInterceptionDecision.Allow();
        }

        if (!_registry.TryGet(context.ShipId, out ShipFuelTank? tank))
        {
            return ActionInterceptionDecision.Block(
                new DomainError(
                    "Fuel.TankNotRegistered",
                    $"Fuel tank for ship '{context.ShipId}' is not registered."),
                _ruleId);
        }

        long requiredFuel = policy.CalculateRequiredFuel(context);
        if (!tank.CanConsume(requiredFuel))
        {
            IDomainEvent blockedEvent = policy.CreateBlockedEvent(context, requiredFuel, tank.Balance);
            context.RecordDomainEvent(blockedEvent);
            return ActionInterceptionDecision.Block(
                policy.CreateInsufficientFuelError(context, requiredFuel, tank.Balance),
                _ruleId);
        }

        return ActionInterceptionDecision.Allow();
    }

    public void AfterActionCommitted(BattleActionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (!_policiesByActionType.TryGetValue(context.ActionType, out IFuelActionCostPolicy? policy))
        {
            return;
        }

        if (!_registry.TryGet(context.ShipId, out ShipFuelTank? tank))
        {
            return;
        }

        long requiredFuel = policy.CalculateRequiredFuel(context);
        if (requiredFuel == 0)
        {
            return;
        }

        _ = tank.Consume(requiredFuel);

        IReadOnlyList<IDomainEvent> events = tank.DomainEvents;
        for (int i = 0; i < events.Count; i++)
        {
            context.RecordDomainEvent(events[i]);
        }

        tank.ClearDomainEvents();
    }
}
