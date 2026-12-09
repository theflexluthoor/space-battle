using SpaceBattle.BattleCore.Abstractions;
using SpaceBattle.BattleCore.Policies;
using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.BattleCore.Session;

/// <summary>
/// Immutable frame-level Read Model projecting the complete battle sector state for observers (Context 6 boundary).
/// </summary>
public sealed record SectorRadarSnapshot(
    SessionId SessionId,
    int TickNumber,
    BattleSessionStatus Status,
    SectorBounds SectorBounds,
    IReadOnlyList<FleetTelemetrySnapshot> Fleets,
    IReadOnlyList<MissileTelemetry> ActiveMissiles,
    BattleOutcomeEvaluation Outcome);
