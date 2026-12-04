using SpaceBattle.BattleCore.Abstractions;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Commands;

/// <summary>
/// Composite battle command executing an ordered sequence of commands for a single ship
/// and short-circuiting on the first domain failure (OCP + LSP object composition).
/// </summary>
public sealed class MacroBattleCommand : IBattleCommand
{
    public const string CanonicalType = "Battle.Macro";

    private readonly IBattleCommand[] _commands;

    private MacroBattleCommand(ShipId shipId, IBattleCommand[] commands)
    {
        ShipId = shipId;
        _commands = commands;
    }

    public ShipId ShipId { get; }

    public string CommandType => CanonicalType;

    public IReadOnlyList<IBattleCommand> Commands => _commands;

    public static DomainResult<MacroBattleCommand> Create(ShipId shipId, IEnumerable<IBattleCommand> commands)
    {
        ArgumentNullException.ThrowIfNull(commands);

        if (shipId.IsEmpty)
        {
            return DomainResult.Failure<MacroBattleCommand>("Command.EmptyShipId", "ShipId cannot be empty.");
        }

        List<IBattleCommand> validated = [];
        foreach (IBattleCommand command in commands)
        {
            if (command is null)
            {
                return DomainResult.Failure<MacroBattleCommand>(
                    "Command.NullNestedCommand",
                    "MacroBattleCommand cannot contain null commands.");
            }

            if (command.ShipId != shipId)
            {
                return DomainResult.Failure<MacroBattleCommand>(
                    "Command.MismatchedShipId",
                    $"Nested command targets ship '{command.ShipId}', expected '{shipId}'.");
            }

            validated.Add(command);
        }

        if (validated.Count == 0)
        {
            return DomainResult.Failure<MacroBattleCommand>(
                "Command.EmptyMacro",
                "MacroBattleCommand must contain at least one nested command.");
        }

        return DomainResult.Success(new MacroBattleCommand(shipId, [.. validated]));
    }

    public DomainResult Execute(IBattleCommandContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        foreach (IBattleCommand command in _commands)
        {
            DomainResult result = command.Execute(context);
            if (result.IsFailure)
            {
                return result;
            }
        }

        return DomainResult.Success();
    }
}
