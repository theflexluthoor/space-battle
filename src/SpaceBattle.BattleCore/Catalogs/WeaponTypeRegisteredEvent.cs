using SpaceBattle.Contracts.Events;

namespace SpaceBattle.BattleCore.Catalogs;

/// <summary>
/// Domain event recorded when a weapon type is registered in <see cref="WeaponCatalog"/> (Flow 3.8).
/// </summary>
public sealed record WeaponTypeRegisteredEvent : IDomainEvent
{
    public WeaponTypeRegisteredEvent(Guid eventId, DateTimeOffset occurredAtUtc, WeaponTypeId weaponTypeId, string name)
    {
        if (eventId == Guid.Empty)
        {
            throw new ArgumentException("EventId cannot be empty.", nameof(eventId));
        }

        if (occurredAtUtc == default)
        {
            throw new ArgumentException("OccurredAtUtc cannot be default.", nameof(occurredAtUtc));
        }

        if (weaponTypeId.IsEmpty)
        {
            throw new ArgumentException("WeaponTypeId cannot be empty.", nameof(weaponTypeId));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        EventId = eventId;
        OccurredAtUtc = occurredAtUtc.ToUniversalTime();
        WeaponTypeId = weaponTypeId;
        Name = name.Trim();
    }

    public Guid EventId { get; }

    public DateTimeOffset OccurredAtUtc { get; }

    public WeaponTypeId WeaponTypeId { get; }

    public string Name { get; }
}
