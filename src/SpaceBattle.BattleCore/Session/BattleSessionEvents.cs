using System.Text.Json.Serialization;

using SpaceBattle.BattleCore.Policies;
using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.BattleCore.Session;

/// <summary>
/// Domain event emitted when a battle session passes readiness validation and begins running (Flow 3.1).
/// </summary>
public sealed record BattleSessionInitializedEvent : IDomainEvent
{
    [JsonConstructor]
    public BattleSessionInitializedEvent(
        Guid eventId,
        DateTimeOffset occurredAtUtc,
        SessionId sessionId,
        SeasonId seasonId,
        FleetId firstFleetId,
        PlayerId firstPlayerId,
        FleetId secondFleetId,
        PlayerId secondPlayerId,
        int maxTicks,
        int seed,
        bool isRated)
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

        if (seasonId.IsEmpty)
        {
            throw new ArgumentException("SeasonId cannot be empty.", nameof(seasonId));
        }

        if (firstFleetId.IsEmpty)
        {
            throw new ArgumentException("FirstFleetId cannot be empty.", nameof(firstFleetId));
        }

        if (firstPlayerId.IsEmpty)
        {
            throw new ArgumentException("FirstPlayerId cannot be empty.", nameof(firstPlayerId));
        }

        if (secondFleetId.IsEmpty)
        {
            throw new ArgumentException("SecondFleetId cannot be empty.", nameof(secondFleetId));
        }

        if (secondPlayerId.IsEmpty)
        {
            throw new ArgumentException("SecondPlayerId cannot be empty.", nameof(secondPlayerId));
        }

        if (maxTicks <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxTicks), maxTicks, "MaxTicks must be strictly positive.");
        }

        EventId = eventId;
        OccurredAtUtc = occurredAtUtc.ToUniversalTime();
        SessionId = sessionId;
        SeasonId = seasonId;
        FirstFleetId = firstFleetId;
        FirstPlayerId = firstPlayerId;
        SecondFleetId = secondFleetId;
        SecondPlayerId = secondPlayerId;
        MaxTicks = maxTicks;
        Seed = seed;
        IsRated = isRated;
    }

    public Guid EventId { get; }

    public DateTimeOffset OccurredAtUtc { get; }

    public SessionId SessionId { get; }

    public SeasonId SeasonId { get; }

    public FleetId FirstFleetId { get; }

    public PlayerId FirstPlayerId { get; }

    public FleetId SecondFleetId { get; }

    public PlayerId SecondPlayerId { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int MaxTicks { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int Seed { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public bool IsRated { get; }
}

/// <summary>
/// Domain event emitted when a battle session is cancelled due to a readiness invariant violation (Flow 3.10).
/// </summary>
public sealed record BattleSessionCancelledEvent : IDomainEvent
{
    [JsonConstructor]
    public BattleSessionCancelledEvent(
        Guid eventId,
        DateTimeOffset occurredAtUtc,
        SessionId sessionId,
        string errorCode,
        string reason)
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

        ArgumentException.ThrowIfNullOrWhiteSpace(errorCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        EventId = eventId;
        OccurredAtUtc = occurredAtUtc.ToUniversalTime();
        SessionId = sessionId;
        ErrorCode = errorCode;
        Reason = reason;
    }

    public Guid EventId { get; }

    public DateTimeOffset OccurredAtUtc { get; }

    public SessionId SessionId { get; }

    public string ErrorCode { get; }

    public string Reason { get; }
}

/// <summary>
/// Domain event emitted at the start of every battle simulation tick (Flow 3.1).
/// </summary>
public sealed record BattleTickIncrementedEvent : IDomainEvent
{
    [JsonConstructor]
    public BattleTickIncrementedEvent(
        Guid eventId,
        DateTimeOffset occurredAtUtc,
        SessionId sessionId,
        int tickNumber)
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

        EventId = eventId;
        OccurredAtUtc = occurredAtUtc.ToUniversalTime();
        SessionId = sessionId;
        TickNumber = tickNumber;
    }

    public Guid EventId { get; }

    public DateTimeOffset OccurredAtUtc { get; }

    public SessionId SessionId { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int TickNumber { get; }
}

/// <summary>
/// Domain event emitted when a rule interceptor blocks a ship action prior to state mutation (Flow 4.1-4.3, 4.7).
/// </summary>
public sealed record BattleCommandBlockedEvent : IDomainEvent
{
    [JsonConstructor]
    public BattleCommandBlockedEvent(
        Guid eventId,
        DateTimeOffset occurredAtUtc,
        SessionId sessionId,
        int tickNumber,
        FleetId fleetId,
        ShipId shipId,
        string actionType,
        RuleId? blockedByRuleId,
        string errorCode,
        string reason)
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

        ArgumentException.ThrowIfNullOrWhiteSpace(actionType);

        if (blockedByRuleId is { IsEmpty: true })
        {
            throw new ArgumentException("BlockedByRuleId cannot be empty when specified.", nameof(blockedByRuleId));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(errorCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        EventId = eventId;
        OccurredAtUtc = occurredAtUtc.ToUniversalTime();
        SessionId = sessionId;
        TickNumber = tickNumber;
        FleetId = fleetId;
        ShipId = shipId;
        ActionType = actionType;
        BlockedByRuleId = blockedByRuleId;
        ErrorCode = errorCode;
        Reason = reason;
    }

    public Guid EventId { get; }

    public DateTimeOffset OccurredAtUtc { get; }

    public SessionId SessionId { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int TickNumber { get; }

    public FleetId FleetId { get; }

    public ShipId ShipId { get; }

    public string ActionType { get; }

    public RuleId? BlockedByRuleId { get; }

    public string ErrorCode { get; }

    public string Reason { get; }
}

/// <summary>
/// Domain event emitted when BattleCore rejects an invalid or unauthorized ship command during a tick.
/// </summary>
public sealed record BattleCommandRejectedEvent : IDomainEvent
{
    [JsonConstructor]
    public BattleCommandRejectedEvent(
        Guid eventId,
        DateTimeOffset occurredAtUtc,
        SessionId sessionId,
        int tickNumber,
        FleetId fleetId,
        ShipId shipId,
        string actionType,
        string errorCode,
        string reason)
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

        ArgumentException.ThrowIfNullOrWhiteSpace(actionType);
        ArgumentException.ThrowIfNullOrWhiteSpace(errorCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        EventId = eventId;
        OccurredAtUtc = occurredAtUtc.ToUniversalTime();
        SessionId = sessionId;
        TickNumber = tickNumber;
        FleetId = fleetId;
        ShipId = shipId;
        ActionType = actionType;
        ErrorCode = errorCode;
        Reason = reason;
    }

    public Guid EventId { get; }

    public DateTimeOffset OccurredAtUtc { get; }

    public SessionId SessionId { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int TickNumber { get; }

    public FleetId FleetId { get; }

    public ShipId ShipId { get; }

    public string ActionType { get; }

    public string ErrorCode { get; }

    public string Reason { get; }
}

/// <summary>
/// Domain event emitted when a battle session finishes with victory or draw (Flow 3.6, 3.11).
/// </summary>
public sealed record BattleSessionFinishedEvent : IDomainEvent
{
    [JsonConstructor]
    public BattleSessionFinishedEvent(
        Guid eventId,
        DateTimeOffset occurredAtUtc,
        SessionId sessionId,
        int totalTicks,
        BattleOutcomeEvaluation outcome)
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

        if (totalTicks < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(totalTicks), totalTicks, "TotalTicks cannot be negative.");
        }

        ArgumentNullException.ThrowIfNull(outcome);

        EventId = eventId;
        OccurredAtUtc = occurredAtUtc.ToUniversalTime();
        SessionId = sessionId;
        TotalTicks = totalTicks;
        Outcome = outcome;
    }

    public Guid EventId { get; }

    public DateTimeOffset OccurredAtUtc { get; }

    public SessionId SessionId { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int TotalTicks { get; }

    public BattleOutcomeEvaluation Outcome { get; }
}

/// <summary>
/// Domain event emitted when a post-commit rule hook throws after a ship action has already mutated session state.
/// Distinct from <see cref="BattleCommandRejectedEvent"/> so committed actions are never misreported as rejected.
/// </summary>
public sealed record BattlePostCommitHookFailedEvent : IDomainEvent
{
    [JsonConstructor]
    public BattlePostCommitHookFailedEvent(
        Guid eventId,
        DateTimeOffset occurredAtUtc,
        SessionId sessionId,
        int tickNumber,
        FleetId fleetId,
        ShipId shipId,
        string actionType,
        string errorCode,
        string errorMessage)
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

        ArgumentException.ThrowIfNullOrWhiteSpace(actionType);
        ArgumentException.ThrowIfNullOrWhiteSpace(errorCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(errorMessage);

        EventId = eventId;
        OccurredAtUtc = occurredAtUtc.ToUniversalTime();
        SessionId = sessionId;
        TickNumber = tickNumber;
        FleetId = fleetId;
        ShipId = shipId;
        ActionType = actionType;
        ErrorCode = errorCode;
        ErrorMessage = errorMessage;
    }

    public Guid EventId { get; }

    public DateTimeOffset OccurredAtUtc { get; }

    public SessionId SessionId { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int TickNumber { get; }

    public FleetId FleetId { get; }

    public ShipId ShipId { get; }

    public string ActionType { get; }

    public string ErrorCode { get; }

    public string ErrorMessage { get; }
}
