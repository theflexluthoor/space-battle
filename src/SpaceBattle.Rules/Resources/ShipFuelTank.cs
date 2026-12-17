using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.Rules.Resources;

/// <summary>
/// Aggregate root managing a ship's fuel reserve with strict bounds 0 &lt;= Balance &lt;= Capacity (Flows 4.1, 4.2, 4.6).
/// </summary>
public sealed class ShipFuelTank
{
    private readonly List<IDomainEvent> _domainEvents = [];
    private readonly TimeProvider _timeProvider;

    private ShipFuelTank(ShipId shipId, int capacity, int initialBalance, TimeProvider timeProvider)
    {
        ShipId = shipId;
        Capacity = capacity;
        Balance = initialBalance;
        _timeProvider = timeProvider;
    }

    public ShipId ShipId { get; }

    public int Capacity { get; }

    public int Balance { get; private set; }

    public int RemainingCapacity => Capacity - Balance;

    public bool IsEmpty => Balance == 0;

    public bool IsFull => Balance == Capacity;

    public IReadOnlyList<IDomainEvent> DomainEvents => Array.AsReadOnly(_domainEvents.ToArray());

    public static DomainResult<ShipFuelTank> Create(
        ShipId shipId,
        int capacity,
        int initialBalance,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);

        if (shipId.IsEmpty)
        {
            return DomainResult.Failure<ShipFuelTank>("FuelTank.EmptyShipId", "ShipId cannot be empty.");
        }

        if (capacity < 0)
        {
            return DomainResult.Failure<ShipFuelTank>(
                "FuelTank.NegativeCapacity",
                "Fuel tank capacity cannot be negative.");
        }

        if (initialBalance < 0)
        {
            return DomainResult.Failure<ShipFuelTank>(
                "FuelTank.NegativeBalance",
                "Initial fuel balance cannot be negative.");
        }

        if (initialBalance > capacity)
        {
            return DomainResult.Failure<ShipFuelTank>(
                "FuelTank.BalanceExceedsCapacity",
                $"Initial fuel balance ({initialBalance}) cannot exceed tank capacity ({capacity}).");
        }

        return DomainResult.Success(new ShipFuelTank(shipId, capacity, initialBalance, timeProvider));
    }

    public static DomainResult<ShipFuelTank> CreateFull(ShipId shipId, int capacity, TimeProvider timeProvider)
    {
        return Create(shipId, capacity, capacity, timeProvider);
    }

    public bool CanConsume(long amount)
    {
        return amount >= 0 && Balance >= amount;
    }

    public DomainResult Consume(long amount)
    {
        if (amount < 0)
        {
            return DomainResult.Failure(
                "FuelTank.NegativeConsumption",
                "Fuel consumption amount cannot be negative.");
        }

        if (amount > Balance)
        {
            return DomainResult.Failure(
                "FuelTank.InsufficientFuel",
                $"Ship '{ShipId}' requires {amount} fuel but only {Balance} is available.");
        }

        int consumed = (int)amount;
        Balance -= consumed;
        _domainEvents.Add(new FuelConsumedEvent(
            Guid.NewGuid(),
            _timeProvider.GetUtcNow(),
            ShipId,
            consumed,
            Balance,
            Capacity));

        return DomainResult.Success();
    }

    public DomainResult Refill(int amount)
    {
        if (amount <= 0)
        {
            return DomainResult.Failure(
                "FuelTank.InvalidRefillAmount",
                "Fuel refill amount must be strictly positive.");
        }

        if (amount > RemainingCapacity)
        {
            return DomainResult.Failure(
                "FuelTank.CapacityExceeded",
                $"Refilling {amount} fuel would exceed capacity ({Capacity}) for ship '{ShipId}'.");
        }

        Balance += amount;
        _domainEvents.Add(new FuelRefilledEvent(
            Guid.NewGuid(),
            _timeProvider.GetUtcNow(),
            ShipId,
            amount,
            Balance,
            Capacity));

        return DomainResult.Success();
    }

    public void ClearDomainEvents()
    {
        _domainEvents.Clear();
    }
}
