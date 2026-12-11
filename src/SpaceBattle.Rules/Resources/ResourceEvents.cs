using SpaceBattle.BattleCore.Catalogs;
using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.Rules.Resources;

/// <summary>
/// Domain event recorded when fuel is consumed from a ship's fuel tank (Flows 4.1, 4.2).
/// </summary>
public sealed record FuelConsumedEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    ShipId ShipId,
    int Amount,
    int RemainingBalance,
    int Capacity) : IDomainEvent;

/// <summary>
/// Domain event recorded when fuel is refilled into a ship's fuel tank (Flow 4.6).
/// </summary>
public sealed record FuelRefilledEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    ShipId ShipId,
    int Amount,
    int NewBalance,
    int Capacity) : IDomainEvent;

/// <summary>
/// Domain event recorded when a ship move command is blocked before coordinate mutation due to insufficient fuel (Flow 4.1).
/// </summary>
public sealed record MoveBlockedByFuelEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    SessionId SessionId,
    int TickNumber,
    FleetId FleetId,
    ShipId ShipId,
    int RequiredFuel,
    int AvailableFuel) : IDomainEvent;

/// <summary>
/// Domain event recorded when a ship rotate command is blocked before heading mutation due to insufficient fuel (Flow 4.2).
/// </summary>
public sealed record RotateBlockedByFuelEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    SessionId SessionId,
    int TickNumber,
    FleetId FleetId,
    ShipId ShipId,
    int RotationSteps,
    int RequiredFuel,
    int AvailableFuel) : IDomainEvent;

/// <summary>
/// Domain event recorded when a missile is consumed from a ship's ammo bay (Flow 4.3).
/// </summary>
public sealed record AmmoConsumedEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    ShipId ShipId,
    int ConsumedCount,
    int RemainingCount,
    int Capacity) : IDomainEvent;

/// <summary>
/// Domain event recorded when a missile launch is blocked because the ship's ammo bay is empty (Flow 4.3).
/// </summary>
public sealed record MissileLaunchBlockedByEmptyAmmoEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    SessionId SessionId,
    int TickNumber,
    FleetId FleetId,
    ShipId ShipId,
    WeaponTypeId? WeaponTypeId) : IDomainEvent;
