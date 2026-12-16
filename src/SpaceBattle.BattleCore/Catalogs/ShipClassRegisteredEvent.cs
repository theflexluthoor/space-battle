using SpaceBattle.Contracts.Events;

namespace SpaceBattle.BattleCore.Catalogs;

/// <summary>
/// Domain event recorded when a ship class is registered in <see cref="ShipClassCatalog"/> (Flow 3.7).
/// </summary>
public sealed record ShipClassRegisteredEvent : IDomainEvent
{
    public ShipClassRegisteredEvent(Guid eventId, DateTimeOffset occurredAtUtc, ShipClassId shipClassId, string name)
    {
        if (eventId == Guid.Empty)
        {
            throw new ArgumentException("EventId cannot be empty.", nameof(eventId));
        }

        if (occurredAtUtc == default)
        {
            throw new ArgumentException("OccurredAtUtc cannot be default.", nameof(occurredAtUtc));
        }

        if (shipClassId.IsEmpty)
        {
            throw new ArgumentException("ShipClassId cannot be empty.", nameof(shipClassId));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        EventId = eventId;
        OccurredAtUtc = occurredAtUtc.ToUniversalTime();
        ShipClassId = shipClassId;
        Name = name.Trim();
    }

    public Guid EventId { get; }

    public DateTimeOffset OccurredAtUtc { get; }

    public ShipClassId ShipClassId { get; }

    public string Name { get; }
}
