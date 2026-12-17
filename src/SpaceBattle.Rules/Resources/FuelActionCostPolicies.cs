using SpaceBattle.BattleCore.Commands;
using SpaceBattle.BattleCore.Extensions;
using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.Rules.Resources;

/// <summary>
/// Polymorphic fuel cost and block-event strategy bound to a canonical action type,
/// eliminating type-based switch/if ladders inside <see cref="FuelConsumptionInterceptor"/> (OCP).
/// </summary>
public interface IFuelActionCostPolicy
{
    string ActionType { get; }

    long CalculateRequiredFuel(BattleActionContext context);

    DomainError CreateInsufficientFuelError(BattleActionContext context, long requiredFuel, int availableFuel);

    IDomainEvent CreateBlockedEvent(BattleActionContext context, long requiredFuel, int availableFuel);
}

/// <summary>
/// Fuel cost policy for straight movement commands (Flow 4.1).
/// </summary>
public sealed class MoveFuelActionPolicy : IFuelActionCostPolicy
{
    private readonly int _costPerMove;

    public MoveFuelActionPolicy(int costPerMove)
    {
        if (costPerMove < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(costPerMove), costPerMove, "Move fuel cost cannot be negative.");
        }

        _costPerMove = costPerMove;
    }

    public string ActionType => MoveShipCommand.CanonicalType;

    public long CalculateRequiredFuel(BattleActionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return _costPerMove;
    }

    public DomainError CreateInsufficientFuelError(BattleActionContext context, long requiredFuel, int availableFuel)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new DomainError(
            "Fuel.InsufficientForMove",
            $"Ship '{context.ShipId}' requires {requiredFuel} fuel to move, but only {availableFuel} is available.");
    }

    public IDomainEvent CreateBlockedEvent(BattleActionContext context, long requiredFuel, int availableFuel)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new MoveBlockedByFuelEvent(
            Guid.NewGuid(),
            context.OccurredAtUtc,
            context.SessionId,
            context.TickNumber,
            context.FleetId,
            context.ShipId,
            requiredFuel,
            availableFuel);
    }
}

/// <summary>
/// Fuel cost policy for ship rotation commands scaled by rotation steps (Flow 4.2).
/// </summary>
public sealed class RotateFuelActionPolicy : IFuelActionCostPolicy
{
    private readonly int _costPerStep;

    public RotateFuelActionPolicy(int costPerStep)
    {
        if (costPerStep < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(costPerStep),
                costPerStep,
                "Rotate fuel cost per step cannot be negative.");
        }

        _costPerStep = costPerStep;
    }

    public string ActionType => RotateShipCommand.CanonicalType;

    public long CalculateRequiredFuel(BattleActionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return (long)_costPerStep * Math.Max(1, context.RotationSteps);
    }

    public DomainError CreateInsufficientFuelError(BattleActionContext context, long requiredFuel, int availableFuel)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new DomainError(
            "Fuel.InsufficientForRotate",
            $"Ship '{context.ShipId}' requires {requiredFuel} fuel to rotate, but only {availableFuel} is available.");
    }

    public IDomainEvent CreateBlockedEvent(BattleActionContext context, long requiredFuel, int availableFuel)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new RotateBlockedByFuelEvent(
            Guid.NewGuid(),
            context.OccurredAtUtc,
            context.SessionId,
            context.TickNumber,
            context.FleetId,
            context.ShipId,
            Math.Max(1, context.RotationSteps),
            requiredFuel,
            availableFuel);
    }
}
