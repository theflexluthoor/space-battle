using System.Text.Json.Serialization;

using SpaceBattle.Contracts.Events;

namespace SpaceBattle.BattleCore.Damage;

/// <summary>
/// Domain event emitted when the battle damage model is configured (Flow 3.9).
/// </summary>
public sealed record DamageModelConfiguredEvent : IDomainEvent
{
    [JsonConstructor]
    public DamageModelConfiguredEvent(
        Guid eventId,
        DateTimeOffset occurredAtUtc,
        DamageModelConfig configuration)
    {
        if (eventId == Guid.Empty)
        {
            throw new ArgumentException("EventId cannot be empty.", nameof(eventId));
        }

        if (occurredAtUtc == default)
        {
            throw new ArgumentException("OccurredAtUtc cannot be default.", nameof(occurredAtUtc));
        }

        if (!configuration.IsInitialized)
        {
            throw new ArgumentException("Configuration must be initialized.", nameof(configuration));
        }

        EventId = eventId;
        OccurredAtUtc = occurredAtUtc.ToUniversalTime();
        Configuration = configuration;
    }

    public Guid EventId { get; }

    public DateTimeOffset OccurredAtUtc { get; }

    public DamageModelConfig Configuration { get; }
}
