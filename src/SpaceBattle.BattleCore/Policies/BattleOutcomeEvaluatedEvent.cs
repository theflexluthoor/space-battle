using SpaceBattle.Contracts.Events;

namespace SpaceBattle.BattleCore.Policies;

/// <summary>
/// Domain event emitted when battle outcome conditions are evaluated on a tick (Flow 3.11).
/// </summary>
public sealed record BattleOutcomeEvaluatedEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    int TickNumber,
    BattleOutcomeEvaluation Evaluation) : IDomainEvent;
