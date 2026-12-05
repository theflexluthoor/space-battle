using SpaceBattle.Contracts.Events;

namespace SpaceBattle.BattleCore.Damage;

/// <summary>
/// Domain event emitted when the battle damage model is configured (Flow 3.9).
/// </summary>
public sealed record DamageModelConfiguredEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    DamageModelConfig Configuration) : IDomainEvent;
