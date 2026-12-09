using SpaceBattle.BattleCore.Abstractions;
using SpaceBattle.BattleCore.Policies;
using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.BattleCore.Session;

/// <summary>
/// Immutable per-fleet telemetry and sensor visibility snapshot for external observers (Context 6 Read Model).
/// </summary>
public sealed record FleetTelemetrySnapshot(
    FleetId FleetId,
    PlayerId PlayerId,
    int AliveShipCount,
    int TotalShipCount,
    bool IsDestroyed,
    IReadOnlyList<ShipTelemetry> Ships,
    FleetVisibilitySnapshot Visibility);
