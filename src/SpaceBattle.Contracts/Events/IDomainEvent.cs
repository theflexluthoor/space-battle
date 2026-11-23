namespace SpaceBattle.Contracts.Events;

/// <summary>
/// Contract for immutable facts recorded inside a bounded context.
/// </summary>
public interface IDomainEvent
{
    Guid EventId { get; }

    DateTimeOffset OccurredAtUtc { get; }
}
