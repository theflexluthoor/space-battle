using System.Text.Json.Serialization;

using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.Rules.Refueling;

/// <summary>
/// Domain event recorded when a refueler selects an allied ship as its refueling target (Flow 4.6).
/// </summary>
public sealed record RefuelerTargetAcquiredEvent : IDomainEvent
{
    [JsonConstructor]
    public RefuelerTargetAcquiredEvent(
        Guid eventId,
        DateTimeOffset occurredAtUtc,
        SessionId sessionId,
        int tickNumber,
        RefuelerId refuelerId,
        FleetId fleetId,
        ShipId targetShipId,
        double distanceToTarget)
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

        if (refuelerId.IsEmpty)
        {
            throw new ArgumentException("RefuelerId cannot be empty.", nameof(refuelerId));
        }

        if (fleetId.IsEmpty)
        {
            throw new ArgumentException("FleetId cannot be empty.", nameof(fleetId));
        }

        if (targetShipId.IsEmpty)
        {
            throw new ArgumentException("TargetShipId cannot be empty.", nameof(targetShipId));
        }

        if (!double.IsFinite(distanceToTarget) || distanceToTarget < 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(distanceToTarget),
                distanceToTarget,
                "DistanceToTarget must be a finite non-negative number.");
        }

        EventId = eventId;
        OccurredAtUtc = occurredAtUtc.ToUniversalTime();
        SessionId = sessionId;
        TickNumber = tickNumber;
        RefuelerId = refuelerId;
        FleetId = fleetId;
        TargetShipId = targetShipId;
        DistanceToTarget = distanceToTarget;
    }

    public Guid EventId { get; }

    public DateTimeOffset OccurredAtUtc { get; }

    public SessionId SessionId { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int TickNumber { get; }

    public RefuelerId RefuelerId { get; }

    public FleetId FleetId { get; }

    public ShipId TargetShipId { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public double DistanceToTarget { get; }
}

/// <summary>
/// Domain event recorded when a refueler moves toward its assigned refueling target (Flow 4.6).
/// </summary>
public sealed record RefuelerMovedEvent : IDomainEvent
{
    [JsonConstructor]
    public RefuelerMovedEvent(
        Guid eventId,
        DateTimeOffset occurredAtUtc,
        RefuelerId refuelerId,
        FleetId fleetId,
        Vector2D previousPosition,
        Vector2D newPosition)
    {
        if (eventId == Guid.Empty)
        {
            throw new ArgumentException("EventId cannot be empty.", nameof(eventId));
        }

        if (occurredAtUtc == default)
        {
            throw new ArgumentException("OccurredAtUtc cannot be default.", nameof(occurredAtUtc));
        }

        if (refuelerId.IsEmpty)
        {
            throw new ArgumentException("RefuelerId cannot be empty.", nameof(refuelerId));
        }

        if (fleetId.IsEmpty)
        {
            throw new ArgumentException("FleetId cannot be empty.", nameof(fleetId));
        }

        EventId = eventId;
        OccurredAtUtc = occurredAtUtc.ToUniversalTime();
        RefuelerId = refuelerId;
        FleetId = fleetId;
        PreviousPosition = previousPosition;
        NewPosition = newPosition;
    }

    public Guid EventId { get; }

    public DateTimeOffset OccurredAtUtc { get; }

    public RefuelerId RefuelerId { get; }

    public FleetId FleetId { get; }

    public Vector2D PreviousPosition { get; }

    public Vector2D NewPosition { get; }
}

/// <summary>
/// Domain event recorded when a refueler docks with a target ship within <c>Dist &lt;= R_dock</c> (Flow 4.6).
/// </summary>
public sealed record RefuelerDockedEvent : IDomainEvent
{
    [JsonConstructor]
    public RefuelerDockedEvent(
        Guid eventId,
        DateTimeOffset occurredAtUtc,
        SessionId sessionId,
        int tickNumber,
        RefuelerId refuelerId,
        FleetId fleetId,
        ShipId targetShipId,
        double distanceToTarget,
        double dockingRadius)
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

        if (refuelerId.IsEmpty)
        {
            throw new ArgumentException("RefuelerId cannot be empty.", nameof(refuelerId));
        }

        if (fleetId.IsEmpty)
        {
            throw new ArgumentException("FleetId cannot be empty.", nameof(fleetId));
        }

        if (targetShipId.IsEmpty)
        {
            throw new ArgumentException("TargetShipId cannot be empty.", nameof(targetShipId));
        }

        if (!double.IsFinite(dockingRadius) || dockingRadius <= 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(dockingRadius),
                dockingRadius,
                "DockingRadius must be strictly positive and finite.");
        }

        if (!double.IsFinite(distanceToTarget) || distanceToTarget < 0.0 || distanceToTarget > dockingRadius)
        {
            throw new ArgumentOutOfRangeException(
                nameof(distanceToTarget),
                distanceToTarget,
                "DistanceToTarget must satisfy 0 <= DistanceToTarget <= DockingRadius.");
        }

        EventId = eventId;
        OccurredAtUtc = occurredAtUtc.ToUniversalTime();
        SessionId = sessionId;
        TickNumber = tickNumber;
        RefuelerId = refuelerId;
        FleetId = fleetId;
        TargetShipId = targetShipId;
        DistanceToTarget = distanceToTarget;
        DockingRadius = dockingRadius;
    }

    public Guid EventId { get; }

    public DateTimeOffset OccurredAtUtc { get; }

    public SessionId SessionId { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int TickNumber { get; }

    public RefuelerId RefuelerId { get; }

    public FleetId FleetId { get; }

    public ShipId TargetShipId { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public double DistanceToTarget { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public double DockingRadius { get; }
}

/// <summary>
/// Domain event recorded when a fuel portion is successfully transferred from a refueler into a ship's tank (Flow 4.6).
/// </summary>
public sealed record RefuelerFuelTransferredEvent : IDomainEvent
{
    [JsonConstructor]
    public RefuelerFuelTransferredEvent(
        Guid eventId,
        DateTimeOffset occurredAtUtc,
        SessionId sessionId,
        int tickNumber,
        RefuelerId refuelerId,
        FleetId fleetId,
        ShipId targetShipId,
        int transferredAmount,
        int remainingRefuelerFuel,
        int targetNewBalance,
        int targetCapacity,
        double distanceToTarget)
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

        if (refuelerId.IsEmpty)
        {
            throw new ArgumentException("RefuelerId cannot be empty.", nameof(refuelerId));
        }

        if (fleetId.IsEmpty)
        {
            throw new ArgumentException("FleetId cannot be empty.", nameof(fleetId));
        }

        if (targetShipId.IsEmpty)
        {
            throw new ArgumentException("TargetShipId cannot be empty.", nameof(targetShipId));
        }

        if (transferredAmount <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(transferredAmount),
                transferredAmount,
                "TransferredAmount must be strictly positive.");
        }

        if (remainingRefuelerFuel < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(remainingRefuelerFuel),
                remainingRefuelerFuel,
                "RemainingRefuelerFuel cannot be negative.");
        }

        if (targetCapacity <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(targetCapacity),
                targetCapacity,
                "TargetCapacity must be strictly positive.");
        }

        if (targetNewBalance < 0 || targetNewBalance > targetCapacity)
        {
            throw new ArgumentOutOfRangeException(
                nameof(targetNewBalance),
                targetNewBalance,
                "TargetNewBalance must lie within [0, TargetCapacity].");
        }

        if (!double.IsFinite(distanceToTarget) || distanceToTarget < 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(distanceToTarget),
                distanceToTarget,
                "DistanceToTarget must be a finite non-negative number.");
        }

        EventId = eventId;
        OccurredAtUtc = occurredAtUtc.ToUniversalTime();
        SessionId = sessionId;
        TickNumber = tickNumber;
        RefuelerId = refuelerId;
        FleetId = fleetId;
        TargetShipId = targetShipId;
        TransferredAmount = transferredAmount;
        RemainingRefuelerFuel = remainingRefuelerFuel;
        TargetNewBalance = targetNewBalance;
        TargetCapacity = targetCapacity;
        DistanceToTarget = distanceToTarget;
    }

    public Guid EventId { get; }

    public DateTimeOffset OccurredAtUtc { get; }

    public SessionId SessionId { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int TickNumber { get; }

    public RefuelerId RefuelerId { get; }

    public FleetId FleetId { get; }

    public ShipId TargetShipId { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int TransferredAmount { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int RemainingRefuelerFuel { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int TargetNewBalance { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int TargetCapacity { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public double DistanceToTarget { get; }
}

/// <summary>
/// Domain event recorded when a refueler aborts pursuit or docking to avoid deadlock or handle target loss (Flow 4.6, HS-8).
/// </summary>
public sealed record RefuelerApproachAbortedEvent : IDomainEvent
{
    [JsonConstructor]
    public RefuelerApproachAbortedEvent(
        Guid eventId,
        DateTimeOffset occurredAtUtc,
        SessionId sessionId,
        int tickNumber,
        RefuelerId refuelerId,
        FleetId fleetId,
        ShipId targetShipId,
        RefuelerAbortReason reason,
        int approachTicksElapsed)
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

        if (refuelerId.IsEmpty)
        {
            throw new ArgumentException("RefuelerId cannot be empty.", nameof(refuelerId));
        }

        if (fleetId.IsEmpty)
        {
            throw new ArgumentException("FleetId cannot be empty.", nameof(fleetId));
        }

        if (targetShipId.IsEmpty)
        {
            throw new ArgumentException("TargetShipId cannot be empty.", nameof(targetShipId));
        }

        if (!Enum.IsDefined(reason))
        {
            throw new ArgumentOutOfRangeException(nameof(reason), reason, "RefuelerAbortReason must be a defined value.");
        }

        if (approachTicksElapsed < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(approachTicksElapsed),
                approachTicksElapsed,
                "ApproachTicksElapsed cannot be negative.");
        }

        EventId = eventId;
        OccurredAtUtc = occurredAtUtc.ToUniversalTime();
        SessionId = sessionId;
        TickNumber = tickNumber;
        RefuelerId = refuelerId;
        FleetId = fleetId;
        TargetShipId = targetShipId;
        Reason = reason;
        ApproachTicksElapsed = approachTicksElapsed;
    }

    public Guid EventId { get; }

    public DateTimeOffset OccurredAtUtc { get; }

    public SessionId SessionId { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int TickNumber { get; }

    public RefuelerId RefuelerId { get; }

    public FleetId FleetId { get; }

    public ShipId TargetShipId { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public RefuelerAbortReason Reason { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int ApproachTicksElapsed { get; }
}
