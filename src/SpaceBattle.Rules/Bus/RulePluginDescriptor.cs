using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.Rules.Bus;

/// <summary>
/// Immutable metadata projection of an attached <see cref="IRulePlugin"/> for <see cref="RuleBusExecutionLog"/>.
/// </summary>
public sealed record RulePluginDescriptor(
    RuleId Id,
    int Priority,
    bool HasActionInterceptor,
    bool HasTickPhaseHook);
