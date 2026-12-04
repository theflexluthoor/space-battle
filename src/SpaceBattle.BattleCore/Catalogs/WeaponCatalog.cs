using System.Diagnostics.CodeAnalysis;

using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Catalogs;

/// <summary>
/// Catalog aggregate managing registration and publication of weapon types (Flow 3.8).
/// </summary>
public sealed class WeaponCatalog
{
    private readonly Dictionary<WeaponTypeId, WeaponType> _items = [];
    private readonly List<IDomainEvent> _domainEvents = [];
    private readonly TimeProvider _timeProvider;

    public WeaponCatalog(TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        _timeProvider = timeProvider;
    }

    public IReadOnlyList<IDomainEvent> DomainEvents => _domainEvents;

    public DomainResult<WeaponType> Register(WeaponType weaponType)
    {
        ArgumentNullException.ThrowIfNull(weaponType);

        if (weaponType.IsPublished)
        {
            return DomainResult.Failure<WeaponType>(
                "WeaponCatalog.AlreadyPublished",
                $"Weapon type '{weaponType.Id}' must be registered as a draft before publication.");
        }

        if (!_items.TryAdd(weaponType.Id, weaponType))
        {
            return DomainResult.Failure<WeaponType>(
                "WeaponCatalog.DuplicateId",
                $"Weapon type '{weaponType.Id}' is already registered.");
        }

        _domainEvents.Add(new WeaponTypeRegisteredEvent(
            Guid.NewGuid(),
            _timeProvider.GetUtcNow(),
            weaponType.Id,
            weaponType.Name));

        return DomainResult.Success(weaponType);
    }

    public DomainResult<WeaponType> Publish(WeaponTypeId id)
    {
        if (!_items.TryGetValue(id, out WeaponType? weaponType))
        {
            return DomainResult.Failure<WeaponType>(
                "WeaponCatalog.NotFound",
                $"Weapon type '{id}' was not found in the catalog.");
        }

        DomainResult publishResult = weaponType.Publish();
        if (publishResult.IsFailure)
        {
            return DomainResult.Failure<WeaponType>(publishResult.Error);
        }

        _domainEvents.Add(new WeaponTypePublishedEvent(
            Guid.NewGuid(),
            _timeProvider.GetUtcNow(),
            weaponType.Id,
            weaponType.Name));

        return DomainResult.Success(weaponType);
    }

    public DomainResult<WeaponType> RegisterAndPublish(WeaponType weaponType)
    {
        DomainResult<WeaponType> registration = Register(weaponType);
        if (registration.IsFailure)
        {
            return registration;
        }

        _ = weaponType.Publish();
        _domainEvents.Add(new WeaponTypePublishedEvent(
            Guid.NewGuid(),
            _timeProvider.GetUtcNow(),
            weaponType.Id,
            weaponType.Name));

        return DomainResult.Success(weaponType);
    }

    public bool TryGet(WeaponTypeId id, [NotNullWhen(true)] out WeaponType? weaponType)
    {
        return _items.TryGetValue(id, out weaponType);
    }

    public IReadOnlyList<WeaponType> GetAll()
    {
        return _items.Values
            .OrderBy(static item => item.Id)
            .ToArray();
    }

    public IReadOnlyList<WeaponType> GetPublished()
    {
        return _items.Values
            .Where(static item => item.IsPublished)
            .OrderBy(static item => item.Id)
            .ToArray();
    }

    public void ClearDomainEvents()
    {
        _domainEvents.Clear();
    }
}
