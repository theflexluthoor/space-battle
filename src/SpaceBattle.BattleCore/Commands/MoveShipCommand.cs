using SpaceBattle.BattleCore.Abstractions;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Commands;

/// <summary>
/// Command instructing a ship to advance straight along its current heading (Flow 3.2).
/// </summary>
public sealed record MoveShipCommand : IBattleCommand
{
    public const string CanonicalType = "Battle.Move";

    private MoveShipCommand(ShipId shipId)
    {
        ShipId = shipId;
    }

    public ShipId ShipId { get; }

    public string CommandType => CanonicalType;

    public static DomainResult<MoveShipCommand> Create(ShipId shipId)
    {
        if (shipId.IsEmpty)
        {
            return DomainResult.Failure<MoveShipCommand>("Command.EmptyShipId", "ShipId cannot be empty.");
        }

        return DomainResult.Success(new MoveShipCommand(shipId));
    }

    public DomainResult Execute(IBattleCommandContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.MoveShip(ShipId);
    }
}
