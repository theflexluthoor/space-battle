using SpaceBattle.BattleCore.Abstractions;
using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.BattleCore.Policies;

/// <summary>
/// Immutable canonically ordered radar visibility projection for a single fleet (Flow 3.12).
/// </summary>
public sealed record FleetVisibilitySnapshot(
    FleetId ObserverFleetId,
    int ComputedAtTick,
    IReadOnlyList<ShipTelemetry> VisibleEnemyShips,
    IReadOnlyList<MissileTelemetry> VisibleMissiles);
