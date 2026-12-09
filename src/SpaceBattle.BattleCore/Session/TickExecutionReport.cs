using SpaceBattle.BattleCore.Policies;
using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.BattleCore.Session;

/// <summary>
/// Immutable result produced by executing a single deterministic battle tick (Flows 3.1, 3.6).
/// </summary>
public sealed record TickExecutionReport(
    SessionId SessionId,
    int TickNumber,
    BattleSessionStatus Status,
    BattleOutcomeEvaluation Outcome,
    SectorRadarSnapshot RadarSnapshot,
    IReadOnlyList<IDomainEvent> TickEvents,
    BattleSessionCompletedEvent? CompletedEvent);
