namespace SpaceBattle.Contracts.Events;

/// <summary>
/// Port for consuming integration events published by another bounded context.
/// </summary>
/// <typeparam name="TEvent">Type of integration event consumed.</typeparam>
public interface IIntegrationEventConsumer<in TEvent>
    where TEvent : class, IIntegrationEvent
{
    Task HandleAsync(TEvent integrationEvent, CancellationToken cancellationToken = default);
}
