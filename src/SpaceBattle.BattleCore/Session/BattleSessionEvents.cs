using SpaceBattle.BattleCore.Policies;
using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.BattleCore.Session;

/// <summary>
/// Domain event emitted when a battle session passes readiness validation and begins running (Flow 3.1).
/// </summary>
public sealed record BattleSessionInitializedEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    SessionId SessionId,
    SeasonId SeasonId,
    FleetId FirstFleetId,
    PlayerId FirstPlayerId,
    FleetId SecondFleetId,
    PlayerId SecondPlayerId,
    int MaxTicks,
    int Seed,
    bool IsRated) : IDomainEvent;

/// <summary>
/// Domain event emitted when a battle session is cancelled due to a readiness invariant violation (Flow 3.10).
/// </summary>
public sealed record BattleSessionCancelledEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    SessionId SessionId,
    string ErrorCode,
    string Reason) : IDomainEvent;

/// <summary>
/// Domain event emitted at the start of every battle simulation tick (Flow 3.1).
/// </summary>
public sealed record BattleTickIncrementedEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    SessionId SessionId,
    int TickNumber) : IDomainEvent;

/// <summary>
/// Domain event emitted when a rule interceptor blocks a ship action prior to state mutation (Flow 4.1-4.3, 4.7).
/// </summary>
public sealed record BattleCommandBlockedEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    SessionId SessionId,
    int TickNumber,
    FleetId FleetId,
    ShipId ShipId,
    string ActionType,
    RuleId? BlockedByRuleId,
    string ErrorCode,
    string Reason) : IDomainEvent;

/// <summary>
/// Domain event emitted when BattleCore rejects an invalid or unauthorized ship command during a tick.
/// </summary>
public sealed record BattleCommandRejectedEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    SessionId SessionId,
    int TickNumber,
    FleetId FleetId,
    ShipId ShipId,
    string ActionType,
    string ErrorCode,
    string Reason) : IDomainEvent;

/// <summary>
/// Domain event emitted when a battle session finishes with victory or draw (Flow 3.6, 3.11).
/// </summary>
public sealed record BattleSessionFinishedEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    SessionId SessionId,
    int TotalTicks,
    BattleOutcomeEvaluation Outcome) : IDomainEvent;
