using System.Diagnostics.CodeAnalysis;

using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Catalogs;

/// <summary>
/// Catalog aggregate managing registration and publication of ship classes (Flow 3.7).
/// </summary>
public sealed class ShipClassCatalog
{
    private readonly Dictionary<ShipClassId, ShipClass> _items = [];
    private readonly List<IDomainEvent> _domainEvents = [];
    private readonly TimeProvider _timeProvider;

    public ShipClassCatalog(TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        _timeProvider = timeProvider;
    }

    public IReadOnlyList<IDomainEvent> DomainEvents => _domainEvents;

    public DomainResult<ShipClass> Register(ShipClass shipClass)
    {
        ArgumentNullException.ThrowIfNull(shipClass);

        if (shipClass.IsPublished)
        {
            return DomainResult.Failure<ShipClass>(
                "ShipClassCatalog.AlreadyPublished",
                $"Ship class '{shipClass.Id}' must be registered as a draft before publication.");
        }

        if (!_items.TryAdd(shipClass.Id, shipClass))
        {
            return DomainResult.Failure<ShipClass>(
                "ShipClassCatalog.DuplicateId",
                $"Ship class '{shipClass.Id}' is already registered.");
        }

        _domainEvents.Add(new ShipClassRegisteredEvent(
            Guid.NewGuid(),
            _timeProvider.GetUtcNow(),
            shipClass.Id,
            shipClass.Name));

        return DomainResult.Success(shipClass);
    }

    public DomainResult<ShipClass> Publish(ShipClassId id)
    {
        if (!_items.TryGetValue(id, out ShipClass? shipClass))
        {
            return DomainResult.Failure<ShipClass>(
                "ShipClassCatalog.NotFound",
                $"Ship class '{id}' was not found in the catalog.");
        }

        DomainResult publishResult = shipClass.Publish();
        if (publishResult.IsFailure)
        {
            return DomainResult.Failure<ShipClass>(publishResult.Error);
        }

        _domainEvents.Add(new ShipClassPublishedEvent(
            Guid.NewGuid(),
            _timeProvider.GetUtcNow(),
            shipClass.Id,
            shipClass.Name));

        return DomainResult.Success(shipClass);
    }

    public DomainResult<ShipClass> RegisterAndPublish(ShipClass shipClass)
    {
        DomainResult<ShipClass> registration = Register(shipClass);
        if (registration.IsFailure)
        {
            return registration;
        }

        _ = shipClass.Publish();
        _domainEvents.Add(new ShipClassPublishedEvent(
            Guid.NewGuid(),
            _timeProvider.GetUtcNow(),
            shipClass.Id,
            shipClass.Name));

        return DomainResult.Success(shipClass);
    }

    public bool TryGet(ShipClassId id, [NotNullWhen(true)] out ShipClass? shipClass)
    {
        return _items.TryGetValue(id, out shipClass);
    }

    public IReadOnlyList<ShipClass> GetAll()
    {
        return _items.Values
            .OrderBy(static item => item.Id)
            .ToArray();
    }

    public IReadOnlyList<ShipClass> GetPublished()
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
