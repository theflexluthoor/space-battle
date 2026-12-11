using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.Rules.Resources;

/// <summary>
/// Immutable per-ship fuel and missile ammunition telemetry projection (Read Model).
/// </summary>
public sealed record ShipResourceEntry(
    ShipId ShipId,
    int? FuelBalance,
    int? FuelCapacity,
    int? AmmoCount,
    int? AmmoCapacity);
