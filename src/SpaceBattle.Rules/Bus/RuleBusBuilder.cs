using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.Rules.Bus;

/// <summary>
/// Validating builder assembling a deterministic <see cref="RuleBus"/> sorted by (Priority ASC, RuleId ASC) (HS-9).
/// </summary>
public sealed class RuleBusBuilder : IRuleBusBuilder
{
    private readonly List<IRulePlugin> _plugins = [];
    private readonly TimeProvider _timeProvider;

    public RuleBusBuilder(TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        _timeProvider = timeProvider;
    }

    public IRuleBusBuilder AddPlugin(IRulePlugin plugin)
    {
        _plugins.Add(plugin);
        return this;
    }

    public DomainResult<RuleBus> Build()
    {
        HashSet<RuleId> seenIds = [];

        foreach (IRulePlugin plugin in _plugins)
        {
            if (plugin is null)
            {
                return DomainResult.Failure<RuleBus>("RuleBus.NullPlugin", "RuleBus cannot contain null plugins.");
            }

            if (plugin.Id.IsEmpty)
            {
                return DomainResult.Failure<RuleBus>("RuleBus.EmptyRuleId", "Every rule plugin must have a non-empty RuleId.");
            }

            if (plugin.ActionInterceptor is null && plugin.TickPhaseHook is null)
            {
                return DomainResult.Failure<RuleBus>(
                    "RuleBus.EmptyPluginBehavior",
                    $"Rule plugin '{plugin.Id}' must supply an ActionInterceptor, a TickPhaseHook, or both.");
            }

            if (!seenIds.Add(plugin.Id))
            {
                return DomainResult.Failure<RuleBus>(
                    "RuleBus.DuplicateRuleId",
                    $"Rule plugin '{plugin.Id}' is registered more than once.");
            }
        }

        IRulePlugin[] orderedPlugins = _plugins
            .OrderBy(static plugin => plugin.Priority)
            .ThenBy(static plugin => plugin.Id)
            .ToArray();

        DateTimeOffset timestamp = _timeProvider.GetUtcNow();
        IDomainEvent[] attachedEvents = new IDomainEvent[orderedPlugins.Length];
        for (int i = 0; i < orderedPlugins.Length; i++)
        {
            IRulePlugin plugin = orderedPlugins[i];
            attachedEvents[i] = new RulePluginAttachedEvent(
                Guid.NewGuid(),
                timestamp,
                plugin.Id,
                plugin.Priority,
                plugin.ActionInterceptor is not null,
                plugin.TickPhaseHook is not null);
        }

        return DomainResult.Success(new RuleBus(orderedPlugins, attachedEvents));
    }
}
