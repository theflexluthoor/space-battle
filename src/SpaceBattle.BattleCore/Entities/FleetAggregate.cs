using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;

using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Entities;

/// <summary>
/// Aggregate root managing a player's fleet of ships and fleet-level destruction status (Flow 3.6).
/// </summary>
public sealed class FleetAggregate
{
    private readonly Dictionary<ShipId, SpaceShip> _shipsById;
    private readonly ReadOnlyCollection<SpaceShip> _orderedShips;
    private readonly List<IDomainEvent> _domainEvents = [];
    private readonly TimeProvider _timeProvider;
    private bool _destroyedEventRecorded;

    private FleetAggregate(
        FleetId id,
        PlayerId playerId,
        SpaceShip[] orderedShips,
        Dictionary<ShipId, SpaceShip> shipsById,
        TimeProvider timeProvider)
    {
        Id = id;
        PlayerId = playerId;
        _orderedShips = Array.AsReadOnly(orderedShips);
        _shipsById = shipsById;
        _timeProvider = timeProvider;
    }

    public FleetId Id { get; }

    public PlayerId PlayerId { get; }

    public IReadOnlyList<SpaceShip> Ships => _orderedShips;

    [JsonIgnore]
    public int AliveShipCount => _orderedShips.Count(static ship => ship.IsAlive);

    [JsonIgnore]
    public bool IsDestroyed => AliveShipCount == 0;

    [JsonIgnore]
    public IReadOnlyList<IDomainEvent> DomainEvents => Array.AsReadOnly(_domainEvents.ToArray());

    public static DomainResult<FleetAggregate> Create(
        FleetId id,
        PlayerId playerId,
        IEnumerable<SpaceShip> ships,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(ships);
        ArgumentNullException.ThrowIfNull(timeProvider);

        if (id.IsEmpty)
        {
            return DomainResult.Failure<FleetAggregate>("Fleet.EmptyId", "Fleet identifier cannot be empty.");
        }

        if (playerId.IsEmpty)
        {
            return DomainResult.Failure<FleetAggregate>("Fleet.EmptyPlayerId", "Player identifier cannot be empty.");
        }

        Dictionary<ShipId, SpaceShip> shipsById = [];
        int aliveCount = 0;

        foreach (SpaceShip ship in ships)
        {
            if (ship is null)
            {
                return DomainResult.Failure<FleetAggregate>("Fleet.NullShip", "Fleet cannot contain null ships.");
            }

            if (ship.FleetId != id)
            {
                return DomainResult.Failure<FleetAggregate>(
                    "Fleet.ForeignShip",
                    $"Ship '{ship.Id}' belongs to fleet '{ship.FleetId}', not '{id}'.");
            }

            if (!shipsById.TryAdd(ship.Id, ship))
            {
                return DomainResult.Failure<FleetAggregate>(
                    "Fleet.DuplicateShipId",
                    $"Ship '{ship.Id}' is listed more than once in fleet '{id}'.");
            }

            if (ship.IsAlive)
            {
                aliveCount++;
            }
        }

        if (shipsById.Count == 0)
        {
            return DomainResult.Failure<FleetAggregate>("Fleet.EmptyShips", "Fleet must contain at least one ship.");
        }

        if (aliveCount == 0)
        {
            return DomainResult.Failure<FleetAggregate>(
                "Fleet.NoAliveShips",
                "Fleet must start with at least one operational ship.");
        }

        SpaceShip[] ordered = shipsById.Values
            .OrderBy(static ship => ship.Id)
            .ToArray();

        return DomainResult.Success(new FleetAggregate(id, playerId, ordered, shipsById, timeProvider));
    }

    public bool TryGetShip(ShipId shipId, [NotNullWhen(true)] out SpaceShip? ship)
    {
        return _shipsById.TryGetValue(shipId, out ship);
    }

    public IReadOnlyList<SpaceShip> GetAliveShips()
    {
        return Array.AsReadOnly(_orderedShips
            .Where(static ship => ship.IsAlive)
            .ToArray());
    }

    public DomainResult ApplyDamageToShip(ShipId shipId, int rawDamage)
    {
        if (!_shipsById.TryGetValue(shipId, out SpaceShip? ship))
        {
            return DomainResult.Failure("Fleet.ShipNotFound", $"Ship '{shipId}' was not found in fleet '{Id}'.");
        }

        DomainResult result = ship.ApplyDamage(rawDamage);
        if (result.IsFailure)
        {
            return result;
        }

        _ = EvaluateStatus();
        return DomainResult.Success();
    }

    public DomainResult ApplyDamageToShip(ShipId shipId, int shieldDamage, int hullDamage)
    {
        if (!_shipsById.TryGetValue(shipId, out SpaceShip? ship))
        {
            return DomainResult.Failure("Fleet.ShipNotFound", $"Ship '{shipId}' was not found in fleet '{Id}'.");
        }

        DomainResult result = ship.ApplyDamage(shieldDamage, hullDamage);
        if (result.IsFailure)
        {
            return result;
        }

        _ = EvaluateStatus();
        return DomainResult.Success();
    }

    public bool EvaluateStatus()
    {
        if (!IsDestroyed || _destroyedEventRecorded)
        {
            return false;
        }

        _destroyedEventRecorded = true;
        _domainEvents.Add(new FleetDestroyedEvent(
            Guid.NewGuid(),
            _timeProvider.GetUtcNow(),
            Id,
            PlayerId));

        return true;
    }

    public void ClearDomainEvents()
    {
        _domainEvents.Clear();
    }
}
