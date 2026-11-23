namespace SpaceBattle.Contracts.Events;

/// <summary>
/// Contract for immutable events crossing bounded context boundaries.
/// </summary>
public interface IIntegrationEvent
{
    Guid EventId { get; }

    DateTimeOffset OccurredAtUtc { get; }
}
