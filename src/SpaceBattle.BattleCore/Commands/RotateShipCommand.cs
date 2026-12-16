using System.Text.Json.Serialization;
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

    [JsonConstructor]
    public RotateShipCommand(ShipId shipId, RotationDirection direction, int steps)
    {
        DomainError? error = Validate(shipId, direction, steps);
        if (error is not null)
        {
            throw new ArgumentException(error.Message);
        }

        ShipId = shipId;
        Direction = direction;
        Steps = steps;
    }

    private RotateShipCommand(ShipId shipId, RotationDirection direction, int steps, bool validated)
    {
        _ = validated;
        ShipId = shipId;
        Direction = direction;
        Steps = steps;
    }

    public ShipId ShipId { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public RotationDirection Direction { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int Steps { get; }

    [JsonIgnore]
    public string CommandType => CanonicalType;

    public static DomainResult<RotateShipCommand> Create(
        ShipId shipId,
        RotationDirection direction,
        int steps = 1)
    {
        DomainError? error = Validate(shipId, direction, steps);
        if (error is not null)
        {
            return DomainResult.Failure<RotateShipCommand>(error);
        }

        return DomainResult.Success(new RotateShipCommand(shipId, direction, steps, validated: true));
    }

    public DomainResult Execute(IBattleCommandContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.RotateShip(ShipId, Direction, Steps);
    }

    private static DomainError? Validate(ShipId shipId, RotationDirection direction, int steps)
    {
        if (shipId.IsEmpty)
        {
            return new DomainError("Command.EmptyShipId", "ShipId cannot be empty.");
        }

        if (direction is not (RotationDirection.Clockwise or RotationDirection.CounterClockwise))
        {
            return new DomainError(
                "Command.InvalidRotationDirection",
                "Rotation direction must be Clockwise or CounterClockwise.");
        }

        if (steps <= 0)
        {
            return new DomainError(
                "Command.InvalidRotationSteps",
                "Rotation steps must be a positive integer.");
        }

        return null;
    }
}
