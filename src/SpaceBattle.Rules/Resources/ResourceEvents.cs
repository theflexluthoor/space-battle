using System.Text.Json.Serialization;

using SpaceBattle.BattleCore.Catalogs;
using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.Rules.Resources;

/// <summary>
/// Domain event recorded when fuel is consumed from a ship's fuel tank (Flows 4.1, 4.2).
/// </summary>
public sealed record FuelConsumedEvent : IDomainEvent
{
    [JsonConstructor]
    public FuelConsumedEvent(
        Guid eventId,
        DateTimeOffset occurredAtUtc,
        ShipId shipId,
        int amount,
        int remainingBalance,
        int capacity)
    {
        if (eventId == Guid.Empty)
        {
            throw new ArgumentException("EventId cannot be empty.", nameof(eventId));
        }

        if (occurredAtUtc == default)
        {
            throw new ArgumentException("OccurredAtUtc cannot be default.", nameof(occurredAtUtc));
        }

        if (shipId.IsEmpty)
        {
            throw new ArgumentException("ShipId cannot be empty.", nameof(shipId));
        }

        if (amount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(amount), amount, "Amount cannot be negative.");
        }

        if (capacity < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity), capacity, "Capacity cannot be negative.");
        }

        if (remainingBalance < 0 || remainingBalance > capacity)
        {
            throw new ArgumentOutOfRangeException(
                nameof(remainingBalance),
                remainingBalance,
                $"RemainingBalance must lie within [0, {capacity}].");
        }

        EventId = eventId;
        OccurredAtUtc = occurredAtUtc.ToUniversalTime();
        ShipId = shipId;
        Amount = amount;
        RemainingBalance = remainingBalance;
        Capacity = capacity;
    }

    public Guid EventId { get; }

    public DateTimeOffset OccurredAtUtc { get; }

    public ShipId ShipId { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int Amount { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int RemainingBalance { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int Capacity { get; }
}

/// <summary>
/// Domain event recorded when fuel is refilled into a ship's fuel tank (Flow 4.6).
/// </summary>
public sealed record FuelRefilledEvent : IDomainEvent
{
    [JsonConstructor]
    public FuelRefilledEvent(
        Guid eventId,
        DateTimeOffset occurredAtUtc,
        ShipId shipId,
        int amount,
        int newBalance,
        int capacity)
    {
        if (eventId == Guid.Empty)
        {
            throw new ArgumentException("EventId cannot be empty.", nameof(eventId));
        }

        if (occurredAtUtc == default)
        {
            throw new ArgumentException("OccurredAtUtc cannot be default.", nameof(occurredAtUtc));
        }

        if (shipId.IsEmpty)
        {
            throw new ArgumentException("ShipId cannot be empty.", nameof(shipId));
        }

        if (amount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(amount), amount, "Amount must be strictly positive.");
        }

        if (capacity < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity), capacity, "Capacity cannot be negative.");
        }

        if (newBalance < 0 || newBalance > capacity)
        {
            throw new ArgumentOutOfRangeException(
                nameof(newBalance),
                newBalance,
                $"NewBalance must lie within [0, {capacity}].");
        }

        EventId = eventId;
        OccurredAtUtc = occurredAtUtc.ToUniversalTime();
        ShipId = shipId;
        Amount = amount;
        NewBalance = newBalance;
        Capacity = capacity;
    }

    public Guid EventId { get; }

    public DateTimeOffset OccurredAtUtc { get; }

    public ShipId ShipId { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int Amount { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int NewBalance { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int Capacity { get; }
}

/// <summary>
/// Domain event recorded when a ship move command is blocked before coordinate mutation due to insufficient fuel (Flow 4.1).
/// </summary>
public sealed record MoveBlockedByFuelEvent : IDomainEvent
{
    [JsonConstructor]
    public MoveBlockedByFuelEvent(
        Guid eventId,
        DateTimeOffset occurredAtUtc,
        SessionId sessionId,
        int tickNumber,
        FleetId fleetId,
        ShipId shipId,
        long requiredFuel,
        int availableFuel)
    {
        if (eventId == Guid.Empty)
        {
            throw new ArgumentException("EventId cannot be empty.", nameof(eventId));
        }

        if (occurredAtUtc == default)
        {
            throw new ArgumentException("OccurredAtUtc cannot be default.", nameof(occurredAtUtc));
        }

        if (sessionId.IsEmpty)
        {
            throw new ArgumentException("SessionId cannot be empty.", nameof(sessionId));
        }

        if (tickNumber < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tickNumber), tickNumber, "TickNumber cannot be negative.");
        }

        if (fleetId.IsEmpty)
        {
            throw new ArgumentException("FleetId cannot be empty.", nameof(fleetId));
        }

        if (shipId.IsEmpty)
        {
            throw new ArgumentException("ShipId cannot be empty.", nameof(shipId));
        }

        if (requiredFuel <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(requiredFuel), requiredFuel, "RequiredFuel must be strictly positive.");
        }

        if (availableFuel < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(availableFuel), availableFuel, "AvailableFuel cannot be negative.");
        }

        EventId = eventId;
        OccurredAtUtc = occurredAtUtc.ToUniversalTime();
        SessionId = sessionId;
        TickNumber = tickNumber;
        FleetId = fleetId;
        ShipId = shipId;
        RequiredFuel = requiredFuel;
        AvailableFuel = availableFuel;
    }

    public Guid EventId { get; }

    public DateTimeOffset OccurredAtUtc { get; }

    public SessionId SessionId { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int TickNumber { get; }

    public FleetId FleetId { get; }

    public ShipId ShipId { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public long RequiredFuel { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int AvailableFuel { get; }
}

/// <summary>
/// Domain event recorded when a ship rotate command is blocked before heading mutation due to insufficient fuel (Flow 4.2).
/// </summary>
public sealed record RotateBlockedByFuelEvent : IDomainEvent
{
    [JsonConstructor]
    public RotateBlockedByFuelEvent(
        Guid eventId,
        DateTimeOffset occurredAtUtc,
        SessionId sessionId,
        int tickNumber,
        FleetId fleetId,
        ShipId shipId,
        int rotationSteps,
        long requiredFuel,
        int availableFuel)
    {
        if (eventId == Guid.Empty)
        {
            throw new ArgumentException("EventId cannot be empty.", nameof(eventId));
        }

        if (occurredAtUtc == default)
        {
            throw new ArgumentException("OccurredAtUtc cannot be default.", nameof(occurredAtUtc));
        }

        if (sessionId.IsEmpty)
        {
            throw new ArgumentException("SessionId cannot be empty.", nameof(sessionId));
        }

        if (tickNumber < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tickNumber), tickNumber, "TickNumber cannot be negative.");
        }

        if (fleetId.IsEmpty)
        {
            throw new ArgumentException("FleetId cannot be empty.", nameof(fleetId));
        }

        if (shipId.IsEmpty)
        {
            throw new ArgumentException("ShipId cannot be empty.", nameof(shipId));
        }

        if (rotationSteps <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(rotationSteps),
                rotationSteps,
                "RotationSteps must be strictly positive.");
        }

        if (requiredFuel <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(requiredFuel), requiredFuel, "RequiredFuel must be strictly positive.");
        }

        if (availableFuel < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(availableFuel), availableFuel, "AvailableFuel cannot be negative.");
        }

        EventId = eventId;
        OccurredAtUtc = occurredAtUtc.ToUniversalTime();
        SessionId = sessionId;
        TickNumber = tickNumber;
        FleetId = fleetId;
        ShipId = shipId;
        RotationSteps = rotationSteps;
        RequiredFuel = requiredFuel;
        AvailableFuel = availableFuel;
    }

    public Guid EventId { get; }

    public DateTimeOffset OccurredAtUtc { get; }

    public SessionId SessionId { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int TickNumber { get; }

    public FleetId FleetId { get; }

    public ShipId ShipId { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int RotationSteps { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public long RequiredFuel { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int AvailableFuel { get; }
}

/// <summary>
/// Domain event recorded when a missile is consumed from a ship's ammo bay (Flow 4.3).
/// </summary>
public sealed record AmmoConsumedEvent : IDomainEvent
{
    [JsonConstructor]
    public AmmoConsumedEvent(
        Guid eventId,
        DateTimeOffset occurredAtUtc,
        ShipId shipId,
        int consumedCount,
        int remainingCount,
        int capacity)
    {
        if (eventId == Guid.Empty)
        {
            throw new ArgumentException("EventId cannot be empty.", nameof(eventId));
        }

        if (occurredAtUtc == default)
        {
            throw new ArgumentException("OccurredAtUtc cannot be default.", nameof(occurredAtUtc));
        }

        if (shipId.IsEmpty)
        {
            throw new ArgumentException("ShipId cannot be empty.", nameof(shipId));
        }

        if (consumedCount <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(consumedCount),
                consumedCount,
                "ConsumedCount must be strictly positive.");
        }

        if (capacity < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity), capacity, "Capacity cannot be negative.");
        }

        if (remainingCount < 0 || remainingCount > capacity)
        {
            throw new ArgumentOutOfRangeException(
                nameof(remainingCount),
                remainingCount,
                $"RemainingCount must lie within [0, {capacity}].");
        }

        EventId = eventId;
        OccurredAtUtc = occurredAtUtc.ToUniversalTime();
        ShipId = shipId;
        ConsumedCount = consumedCount;
        RemainingCount = remainingCount;
        Capacity = capacity;
    }

    public Guid EventId { get; }

    public DateTimeOffset OccurredAtUtc { get; }

    public ShipId ShipId { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int ConsumedCount { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int RemainingCount { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int Capacity { get; }
}

/// <summary>
/// Domain event recorded when a missile launch is blocked because the ship's ammo bay is empty (Flow 4.3).
/// </summary>
public sealed record MissileLaunchBlockedByEmptyAmmoEvent : IDomainEvent
{
    [JsonConstructor]
    public MissileLaunchBlockedByEmptyAmmoEvent(
        Guid eventId,
        DateTimeOffset occurredAtUtc,
        SessionId sessionId,
        int tickNumber,
        FleetId fleetId,
        ShipId shipId,
        WeaponTypeId? weaponTypeId)
    {
        if (eventId == Guid.Empty)
        {
            throw new ArgumentException("EventId cannot be empty.", nameof(eventId));
        }

        if (occurredAtUtc == default)
        {
            throw new ArgumentException("OccurredAtUtc cannot be default.", nameof(occurredAtUtc));
        }

        if (sessionId.IsEmpty)
        {
            throw new ArgumentException("SessionId cannot be empty.", nameof(sessionId));
        }

        if (tickNumber < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tickNumber), tickNumber, "TickNumber cannot be negative.");
        }

        if (fleetId.IsEmpty)
        {
            throw new ArgumentException("FleetId cannot be empty.", nameof(fleetId));
        }

        if (shipId.IsEmpty)
        {
            throw new ArgumentException("ShipId cannot be empty.", nameof(shipId));
        }

        if (weaponTypeId is { IsEmpty: true })
        {
            throw new ArgumentException("WeaponTypeId cannot be empty when specified.", nameof(weaponTypeId));
        }

        EventId = eventId;
        OccurredAtUtc = occurredAtUtc.ToUniversalTime();
        SessionId = sessionId;
        TickNumber = tickNumber;
        FleetId = fleetId;
        ShipId = shipId;
        WeaponTypeId = weaponTypeId;
    }

    public Guid EventId { get; }

    public DateTimeOffset OccurredAtUtc { get; }

    public SessionId SessionId { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int TickNumber { get; }

    public FleetId FleetId { get; }

    public ShipId ShipId { get; }

    public WeaponTypeId? WeaponTypeId { get; }
}
