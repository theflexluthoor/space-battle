using SpaceBattle.BattleCore.Commands;
using SpaceBattle.BattleCore.Extensions;
using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.Rules.Resources;

/// <summary>
/// Two-phase action interceptor enforcing ship missile ammunition prior to launch
/// and deducting 1 missile only after launch confirmation (Flow 4.3; OCP + Guard).
/// </summary>
public sealed class AmmoConsumptionInterceptor : IBattleActionInterceptor
{
    private readonly IShipAmmoRegistry _registry;
    private readonly RuleId? _ruleId;

    public AmmoConsumptionInterceptor(IShipAmmoRegistry registry, RuleId? ruleId = null)
    {
        ArgumentNullException.ThrowIfNull(registry);

        if (ruleId is { IsEmpty: true })
        {
            throw new ArgumentException("RuleId cannot be empty when specified.", nameof(ruleId));
        }

        _registry = registry;
        _ruleId = ruleId;
    }

    public ActionInterceptionDecision BeforeAction(BattleActionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (!string.Equals(context.ActionType, LaunchMissileCommand.CanonicalType, StringComparison.Ordinal))
        {
            return ActionInterceptionDecision.Allow();
        }

        if (!_registry.TryGet(context.ShipId, out ShipAmmoBay? ammoBay))
        {
            return ActionInterceptionDecision.Block(
                new DomainError(
                    "Ammo.BayNotRegistered",
                    $"Ammo bay for ship '{context.ShipId}' is not registered."),
                _ruleId);
        }

        if (!ammoBay.HasAmmo())
        {
            context.RecordDomainEvent(new MissileLaunchBlockedByEmptyAmmoEvent(
                Guid.NewGuid(),
                context.OccurredAtUtc,
                context.SessionId,
                context.TickNumber,
                context.FleetId,
                context.ShipId,
                context.WeaponTypeId));

            return ActionInterceptionDecision.Block(
                new DomainError(
                    "Ammo.Empty",
                    $"Ship '{context.ShipId}' cannot launch a missile because its ammo bay is empty."),
                _ruleId);
        }

        return ActionInterceptionDecision.Allow();
    }

    public void AfterActionCommitted(BattleActionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (!string.Equals(context.ActionType, LaunchMissileCommand.CanonicalType, StringComparison.Ordinal))
        {
            return;
        }

        if (!_registry.TryGet(context.ShipId, out ShipAmmoBay? ammoBay))
        {
            return;
        }

        _ = ammoBay.ConsumeMissile();

        IReadOnlyList<IDomainEvent> events = ammoBay.DomainEvents;
        for (int i = 0; i < events.Count; i++)
        {
            context.RecordDomainEvent(events[i]);
        }

        ammoBay.ClearDomainEvents();
    }
}
