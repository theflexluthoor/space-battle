using SpaceBattle.BattleCore.Abstractions;
using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Commands;

/// <summary>
/// Command instructing a ship to rotate its discrete heading CW or CCW (Flow 3.3).
/// </summary>
public sealed record RotateShipCommand : IBattleCommand
{
    public const string CanonicalType = "Battle.Rotate";

    private RotateShipCommand(ShipId shipId, RotationDirection direction, int steps)
    {
        ShipId = shipId;
        Direction = direction;
        Steps = steps;
    }

    public ShipId ShipId { get; }

    public RotationDirection Direction { get; }

    public int Steps { get; }

    public string CommandType => CanonicalType;

    public static DomainResult<RotateShipCommand> Create(
        ShipId shipId,
        RotationDirection direction,
        int steps = 1)
    {
        if (shipId.IsEmpty)
        {
            return DomainResult.Failure<RotateShipCommand>("Command.EmptyShipId", "ShipId cannot be empty.");
        }

        if (direction is not (RotationDirection.Clockwise or RotationDirection.CounterClockwise))
        {
            return DomainResult.Failure<RotateShipCommand>(
                "Command.InvalidRotationDirection",
                "Rotation direction must be Clockwise or CounterClockwise.");
        }

        if (steps <= 0)
        {
            return DomainResult.Failure<RotateShipCommand>(
                "Command.InvalidRotationSteps",
                "Rotation steps must be a positive integer.");
        }

        return DomainResult.Success(new RotateShipCommand(shipId, direction, steps));
    }

    public DomainResult Execute(IBattleCommandContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.RotateShip(ShipId, Direction, Steps);
    }
}
