using System.Text.Json.Serialization;

using SpaceBattle.Contracts.Events;

namespace SpaceBattle.BattleCore.Policies;

/// <summary>
/// Domain event emitted when a sensor visibility profile is configured (Flow 3.12).
/// </summary>
public sealed record SensorProfileConfiguredEvent : IDomainEvent
{
    [JsonConstructor]
    public SensorProfileConfiguredEvent(
        Guid eventId,
        DateTimeOffset occurredAtUtc,
        SensorProfile profile)
    {
        if (eventId == Guid.Empty)
        {
            throw new ArgumentException("EventId cannot be empty.", nameof(eventId));
        }

        if (occurredAtUtc == default)
        {
            throw new ArgumentException("OccurredAtUtc cannot be default.", nameof(occurredAtUtc));
        }

        if (!profile.IsInitialized)
        {
            throw new ArgumentException("Profile must be initialized.", nameof(profile));
        }

        EventId = eventId;
        OccurredAtUtc = occurredAtUtc.ToUniversalTime();
        Profile = profile;
    }

    public Guid EventId { get; }

    public DateTimeOffset OccurredAtUtc { get; }

    public SensorProfile Profile { get; }
}
