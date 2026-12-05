using SpaceBattle.Contracts.Events;

namespace SpaceBattle.BattleCore.Policies;

/// <summary>
/// Domain event emitted when a sensor visibility profile is configured (Flow 3.12).
/// </summary>
public sealed record SensorProfileConfiguredEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    SensorProfile Profile) : IDomainEvent;
