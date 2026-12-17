using System.Collections.ObjectModel;

using SpaceBattle.BattleCore.Extensions;
using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.Rules.Bus;

/// <summary>
/// Deterministic synchronous rule execution bus implementing <see cref="IRuleExecutionPipeline"/> (Flow 4.7, HS-9).
/// Executes plugins strictly sequentially in canonical (Priority ASC, RuleId ASC) order with short-circuit blocking.
/// </summary>
public sealed class RuleBus : IRuleExecutionPipeline
{
    private readonly ReadOnlyCollection<IRulePlugin> _pluginsView;
    private readonly IRulePlugin[] _actionPlugins;
    private readonly IRulePlugin[] _tickPlugins;
    private readonly ReadOnlyCollection<RulePluginDescriptor> _descriptorsView;
    private readonly List<IDomainEvent> _domainEvents;
    private readonly List<RuleExecutionLogEntry> _entries = [];
    private int _sequenceNumber;

    internal RuleBus(IRulePlugin[] orderedPlugins, IDomainEvent[] initialEvents)
    {
        _pluginsView = Array.AsReadOnly(orderedPlugins);
        _actionPlugins = orderedPlugins
            .Where(static plugin => plugin.ActionInterceptor is not null)
            .ToArray();
        _tickPlugins = orderedPlugins
            .Where(static plugin => plugin.TickPhaseHook is not null)
            .ToArray();
        _descriptorsView = Array.AsReadOnly(orderedPlugins
            .Select(static plugin => new RulePluginDescriptor(
                plugin.Id,
                plugin.Priority,
                plugin.ActionInterceptor is not null,
                plugin.TickPhaseHook is not null))
            .ToArray());
        _domainEvents = [.. initialEvents];
    }

    public IReadOnlyList<IRulePlugin> Plugins => _pluginsView;

    public IReadOnlyList<IDomainEvent> DomainEvents => Array.AsReadOnly(_domainEvents.ToArray());

    public int ExecutionLogCount => _entries.Count;

    public ActionInterceptionDecision BeforeAction(BattleActionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        for (int i = 0; i < _actionPlugins.Length; i++)
        {
            IRulePlugin plugin = _actionPlugins[i];
            ActionInterceptionDecision decision = plugin.ActionInterceptor!.BeforeAction(context);

            if (decision.IsBlocked)
            {
                RuleId blockingRuleId = decision.BlockedByRuleId ?? plugin.Id;
                ActionInterceptionDecision normalized = ActionInterceptionDecision.Block(decision.Reason!, blockingRuleId);

                _entries.Add(new RuleExecutionLogEntry(
                    ++_sequenceNumber,
                    context.TickNumber,
                    plugin.Id,
                    plugin.Priority,
                    RuleExecutionStage.BeforeAction,
                    RuleExecutionOutcome.Blocked,
                    context.ActionType,
                    context.OccurredAtUtc,
                    decision.Reason!.Code));

                return normalized;
            }

            _entries.Add(new RuleExecutionLogEntry(
                ++_sequenceNumber,
                context.TickNumber,
                plugin.Id,
                plugin.Priority,
                RuleExecutionStage.BeforeAction,
                RuleExecutionOutcome.Allowed,
                context.ActionType,
                context.OccurredAtUtc));
        }

        return ActionInterceptionDecision.Allow();
    }

    public void AfterActionCommitted(BattleActionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        for (int i = 0; i < _actionPlugins.Length; i++)
        {
            IRulePlugin plugin = _actionPlugins[i];
            plugin.ActionInterceptor!.AfterActionCommitted(context);

            _entries.Add(new RuleExecutionLogEntry(
                ++_sequenceNumber,
                context.TickNumber,
                plugin.Id,
                plugin.Priority,
                RuleExecutionStage.AfterActionCommitted,
                RuleExecutionOutcome.Committed,
                context.ActionType,
                context.OccurredAtUtc));
        }
    }

    public void OnTickPhase(ITickPhaseContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        for (int i = 0; i < _tickPlugins.Length; i++)
        {
            IRulePlugin plugin = _tickPlugins[i];
            plugin.TickPhaseHook!.OnTickPhase(context);

            _entries.Add(new RuleExecutionLogEntry(
                ++_sequenceNumber,
                context.TickNumber,
                plugin.Id,
                plugin.Priority,
                RuleExecutionStage.TickPhase,
                RuleExecutionOutcome.Executed,
                context.Phase.ToString(),
                context.OccurredAtUtc));
        }

        if (_tickPlugins.Length > 0)
        {
            RuleInterceptorsAppliedEvent appliedEvent = new(
                Guid.NewGuid(),
                context.OccurredAtUtc,
                context.SessionId,
                context.TickNumber,
                context.Phase,
                _tickPlugins.Length);

            _domainEvents.Add(appliedEvent);
            context.RecordDomainEvent(appliedEvent);
        }
    }

    public RuleBusExecutionLog CaptureExecutionLog()
    {
        return new RuleBusExecutionLog(_descriptorsView, _entries);
    }

    public void ClearExecutionLog()
    {
        _entries.Clear();
    }

    public void ClearDomainEvents()
    {
        _domainEvents.Clear();
    }
}
