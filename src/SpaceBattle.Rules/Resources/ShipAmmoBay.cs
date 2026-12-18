using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.Rules.Resources;

/// <summary>
/// Aggregate root managing a ship's missile ammunition reserve with strict invariant 0 &lt;= Count &lt;= Capacity (Flow 4.3).
/// </summary>
public sealed class ShipAmmoBay
{
    private readonly List<IDomainEvent> _domainEvents = [];
    private readonly TimeProvider _timeProvider;

    private ShipAmmoBay(ShipId shipId, int capacity, int initialCount, TimeProvider timeProvider)
    {
        ShipId = shipId;
        Capacity = capacity;
        Count = initialCount;
        _timeProvider = timeProvider;
    }

    public ShipId ShipId { get; }

    public int Capacity { get; }

    public int Count { get; private set; }

    public IReadOnlyList<IDomainEvent> DomainEvents => Array.AsReadOnly(_domainEvents.ToArray());

    public static DomainResult<ShipAmmoBay> Create(
        ShipId shipId,
        int capacity,
        int initialCount,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);

        if (shipId.IsEmpty)
        {
            return DomainResult.Failure<ShipAmmoBay>("AmmoBay.EmptyShipId", "ShipId cannot be empty.");
        }

        if (capacity < 0)
        {
            return DomainResult.Failure<ShipAmmoBay>(
                "AmmoBay.NegativeCapacity",
                "Ammo bay capacity cannot be negative.");
        }

        if (initialCount < 0)
        {
            return DomainResult.Failure<ShipAmmoBay>(
                "AmmoBay.NegativeCount",
                "Initial missile count cannot be negative.");
        }

        if (initialCount > capacity)
        {
            return DomainResult.Failure<ShipAmmoBay>(
                "AmmoBay.CountExceedsCapacity",
                $"Initial missile count ({initialCount}) cannot exceed capacity ({capacity}).");
        }

        return DomainResult.Success(new ShipAmmoBay(shipId, capacity, initialCount, timeProvider));
    }

    public static DomainResult<ShipAmmoBay> CreateFull(ShipId shipId, int capacity, TimeProvider timeProvider)
    {
        return Create(shipId, capacity, capacity, timeProvider);
    }

    public bool HasAmmo()
    {
        return Count > 0;
    }

    public DomainResult ConsumeMissile()
    {
        if (Count == 0)
        {
            return DomainResult.Failure(
                "AmmoBay.Empty",
                $"Ship '{ShipId}' has no missiles remaining in its ammo bay.");
        }

        Count--;
        _domainEvents.Add(new AmmoConsumedEvent(
            Guid.NewGuid(),
            _timeProvider.GetUtcNow(),
            ShipId,
            consumedCount: 1,
            remainingCount: Count,
            Capacity));

        return DomainResult.Success();
    }

    public DomainResult<int> Refill(int amount)
    {
        if (amount <= 0)
        {
            return DomainResult.Failure<int>(
                "AmmoBay.InvalidRefillAmount",
                "Ammo refill amount must be strictly positive.");
        }

        int added = Math.Min(amount, Capacity - Count);
        Count += added;
        return DomainResult.Success(added);
    }

    public void ClearDomainEvents()
    {
        _domainEvents.Clear();
    }
}
