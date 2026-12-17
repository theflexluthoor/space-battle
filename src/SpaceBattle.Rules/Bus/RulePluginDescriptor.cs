using System.Text.Json.Serialization;

using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.Rules.Bus;

/// <summary>
/// Immutable metadata projection of an attached <see cref="IRulePlugin"/> for <see cref="RuleBusExecutionLog"/>.
/// </summary>
public sealed record RulePluginDescriptor
{
    [JsonConstructor]
    public RulePluginDescriptor(
        RuleId id,
        int priority,
        bool hasActionInterceptor,
        bool hasTickPhaseHook)
    {
        if (id.IsEmpty)
        {
            throw new ArgumentException("RuleId cannot be empty.", nameof(id));
        }

        Id = id;
        Priority = priority;
        HasActionInterceptor = hasActionInterceptor;
        HasTickPhaseHook = hasTickPhaseHook;
    }

    public RuleId Id { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int Priority { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public bool HasActionInterceptor { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public bool HasTickPhaseHook { get; }
}
