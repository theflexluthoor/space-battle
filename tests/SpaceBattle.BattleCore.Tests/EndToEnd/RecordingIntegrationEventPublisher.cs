using SpaceBattle.Contracts.Events;

namespace SpaceBattle.BattleCore.Tests.EndToEnd;

/// <summary>
/// In-memory test fake for <see cref="IIntegrationEventPublisher"/> verifying Context 3 to Context 5 handoff.
/// </summary>
internal sealed class RecordingIntegrationEventPublisher : IIntegrationEventPublisher
{
    private readonly List<IIntegrationEvent> _publishedEvents = [];

    public IReadOnlyList<IIntegrationEvent> PublishedEvents => _publishedEvents;

    public Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken = default)
        where TEvent : class, IIntegrationEvent
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        _publishedEvents.Add(integrationEvent);
        return Task.CompletedTask;
    }
}
