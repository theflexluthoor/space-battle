using System.Text.Json.Serialization;

using SpaceBattle.Contracts.Events;

namespace SpaceBattle.BattleCore.Policies;

/// <summary>
/// Domain event emitted when battle outcome conditions are evaluated on a tick (Flow 3.11).
/// </summary>
public sealed record BattleOutcomeEvaluatedEvent : IDomainEvent
{
    [JsonConstructor]
    public BattleOutcomeEvaluatedEvent(
        Guid eventId,
        DateTimeOffset occurredAtUtc,
        int tickNumber,
        BattleOutcomeEvaluation evaluation)
    {
        if (eventId == Guid.Empty)
        {
            throw new ArgumentException("EventId cannot be empty.", nameof(eventId));
        }

        if (occurredAtUtc == default)
        {
            throw new ArgumentException("OccurredAtUtc cannot be default.", nameof(occurredAtUtc));
        }

        if (tickNumber < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tickNumber), tickNumber, "TickNumber cannot be negative.");
        }

        ArgumentNullException.ThrowIfNull(evaluation);

        EventId = eventId;
        OccurredAtUtc = occurredAtUtc.ToUniversalTime();
        TickNumber = tickNumber;
        Evaluation = evaluation;
    }

    public Guid EventId { get; }

    public DateTimeOffset OccurredAtUtc { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int TickNumber { get; }

    public BattleOutcomeEvaluation Evaluation { get; }
}
