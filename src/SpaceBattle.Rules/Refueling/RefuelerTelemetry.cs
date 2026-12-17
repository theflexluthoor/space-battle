using System.Text.Json.Serialization;

using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.Rules.Refueling;

/// <summary>
/// Immutable validated telemetry projection of a refueler unit for <see cref="RefuelingServiceMonitor"/> (Flow 4.6).
/// </summary>
public sealed record RefuelerTelemetry
{
    [JsonConstructor]
    public RefuelerTelemetry(
        RefuelerId refuelerId,
        FleetId fleetId,
        Vector2D position,
        int fuelReserve,
        int fuelCapacity,
        RefuelerStateKind state,
        ShipId? currentTargetShipId,
        int approachTicksElapsed,
        int cooldownRemainingTicks,
        int totalFuelTransferred,
        int completedTransfersCount,
        int abortedAttemptsCount)
    {
        if (refuelerId.IsEmpty)
        {
            throw new ArgumentException("RefuelerId cannot be empty.", nameof(refuelerId));
        }

        if (fleetId.IsEmpty)
        {
            throw new ArgumentException("FleetId cannot be empty.", nameof(fleetId));
        }

        if (fuelCapacity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(fuelCapacity), fuelCapacity, "FuelCapacity must be strictly positive.");
        }

        if (fuelReserve < 0 || fuelReserve > fuelCapacity)
        {
            throw new ArgumentOutOfRangeException(nameof(fuelReserve), fuelReserve, "FuelReserve must be within [0, FuelCapacity].");
        }

        if (!Enum.IsDefined(state))
        {
            throw new ArgumentOutOfRangeException(nameof(state), state, "RefuelerStateKind must be a defined value.");
        }

        if (currentTargetShipId is { IsEmpty: true })
        {
            throw new ArgumentException("CurrentTargetShipId cannot be empty when specified.", nameof(currentTargetShipId));
        }

        if (approachTicksElapsed < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(approachTicksElapsed), approachTicksElapsed, "ApproachTicksElapsed cannot be negative.");
        }

        if (cooldownRemainingTicks < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(cooldownRemainingTicks), cooldownRemainingTicks, "CooldownRemainingTicks cannot be negative.");
        }

        if (totalFuelTransferred < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(totalFuelTransferred), totalFuelTransferred, "TotalFuelTransferred cannot be negative.");
        }

        if (completedTransfersCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(completedTransfersCount), completedTransfersCount, "CompletedTransfersCount cannot be negative.");
        }

        if (abortedAttemptsCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(abortedAttemptsCount), abortedAttemptsCount, "AbortedAttemptsCount cannot be negative.");
        }

        RefuelerId = refuelerId;
        FleetId = fleetId;
        Position = position;
        FuelReserve = fuelReserve;
        FuelCapacity = fuelCapacity;
        State = state;
        CurrentTargetShipId = currentTargetShipId;
        ApproachTicksElapsed = approachTicksElapsed;
        CooldownRemainingTicks = cooldownRemainingTicks;
        TotalFuelTransferred = totalFuelTransferred;
        CompletedTransfersCount = completedTransfersCount;
        AbortedAttemptsCount = abortedAttemptsCount;
    }

    public RefuelerId RefuelerId { get; }

    public FleetId FleetId { get; }

    public Vector2D Position { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int FuelReserve { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int FuelCapacity { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public RefuelerStateKind State { get; }

    public ShipId? CurrentTargetShipId { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int ApproachTicksElapsed { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int CooldownRemainingTicks { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int TotalFuelTransferred { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int CompletedTransfersCount { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int AbortedAttemptsCount { get; }
}
