using System.Text.Json.Serialization;

using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.Rules.Bus;

/// <summary>
/// Immutable diagnostic record capturing a single deterministic plugin execution step (Flow 4.7).
/// </summary>
public sealed record RuleExecutionLogEntry
{
    [JsonConstructor]
    public RuleExecutionLogEntry(
        int sequenceNumber,
        int tickNumber,
        RuleId ruleId,
        int priority,
        RuleExecutionStage stage,
        RuleExecutionOutcome outcome,
        string detail,
        DateTimeOffset occurredAtUtc,
        string? errorCode = null)
    {
        if (sequenceNumber <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(sequenceNumber),
                sequenceNumber,
                "SequenceNumber must be strictly positive.");
        }

        if (tickNumber < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tickNumber), tickNumber, "TickNumber cannot be negative.");
        }

        if (ruleId.IsEmpty)
        {
            throw new ArgumentException("RuleId cannot be empty.", nameof(ruleId));
        }

        if (!Enum.IsDefined(stage))
        {
            throw new ArgumentOutOfRangeException(nameof(stage), stage, "RuleExecutionStage must be a defined value.");
        }

        if (!Enum.IsDefined(outcome))
        {
            throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "RuleExecutionOutcome must be a defined value.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(detail);

        if (occurredAtUtc == default)
        {
            throw new ArgumentException("OccurredAtUtc cannot be default.", nameof(occurredAtUtc));
        }

        if (errorCode is not null && string.IsNullOrWhiteSpace(errorCode))
        {
            throw new ArgumentException("ErrorCode cannot be whitespace when specified.", nameof(errorCode));
        }

        SequenceNumber = sequenceNumber;
        TickNumber = tickNumber;
        RuleId = ruleId;
        Priority = priority;
        Stage = stage;
        Outcome = outcome;
        Detail = detail;
        OccurredAtUtc = occurredAtUtc.ToUniversalTime();
        ErrorCode = errorCode;
    }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int SequenceNumber { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int TickNumber { get; }

    public RuleId RuleId { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int Priority { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public RuleExecutionStage Stage { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public RuleExecutionOutcome Outcome { get; }

    public string Detail { get; }

    public DateTimeOffset OccurredAtUtc { get; }

    public string? ErrorCode { get; }
}
