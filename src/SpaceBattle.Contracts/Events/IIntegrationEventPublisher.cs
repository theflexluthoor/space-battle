namespace SpaceBattle.Contracts.Events;

/// <summary>
/// Port for publishing integration events to subscribers in other bounded contexts.
/// </summary>
public interface IIntegrationEventPublisher
{
    Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken = default)
        where TEvent : class, IIntegrationEvent;
}
