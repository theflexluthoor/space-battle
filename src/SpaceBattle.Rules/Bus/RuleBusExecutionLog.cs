namespace SpaceBattle.Rules.Bus;

/// <summary>
/// Immutable Read Model snapshot of plugins attached to <see cref="RuleBus"/> and their execution trace (Flow 4.7).
/// </summary>
public sealed record RuleBusExecutionLog(
    IReadOnlyList<RulePluginDescriptor> AttachedPlugins,
    IReadOnlyList<RuleExecutionLogEntry> Entries);
