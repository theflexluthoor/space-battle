using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.Rules.Bus;

/// <summary>
/// Immutable diagnostic record capturing a single deterministic plugin execution step (Flow 4.7).
/// </summary>
public sealed record RuleExecutionLogEntry(
    int SequenceNumber,
    int TickNumber,
    RuleId RuleId,
    int Priority,
    RuleExecutionStage Stage,
    RuleExecutionOutcome Outcome,
    string Detail,
    DateTimeOffset OccurredAtUtc,
    string? ErrorCode = null);
