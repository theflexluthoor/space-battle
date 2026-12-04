using SpaceBattle.BattleCore.Catalogs;
using SpaceBattle.BattleCore.Entities;
using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.BattleCore.Abstractions;

/// <summary>
/// Immutable telemetry projection of a space ship exposed to bot decision logic (Context 1 boundary).
/// </summary>
public sealed record ShipTelemetry(
    ShipId Id,
    FleetId FleetId,
    ShipClassId ShipClassId,
    Vector2D Position,
    DiscreteAngle Heading,
    double Speed,
    HitPoints Shield,
    HitPoints Hull,
    ShipStatus Status);
