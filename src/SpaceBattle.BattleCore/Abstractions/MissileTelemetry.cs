using SpaceBattle.BattleCore.Catalogs;
using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.BattleCore.Abstractions;

/// <summary>
/// Immutable telemetry projection of a missile exposed to bot decision logic (Context 1 boundary).
/// </summary>
public sealed record MissileTelemetry(
    MissileId Id,
    FleetId OwnerFleetId,
    ShipId LauncherShipId,
    WeaponTypeId WeaponTypeId,
    Vector2D Position,
    Vector2D Velocity,
    bool IsActive);
