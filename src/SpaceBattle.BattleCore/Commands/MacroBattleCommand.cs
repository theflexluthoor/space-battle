using System.Collections.ObjectModel;
using System.Text.Json.Serialization;
using SpaceBattle.BattleCore.Abstractions;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Commands;

/// <summary>
/// Composite battle command executing an ordered sequence of commands for a single ship
/// and short-circuiting on the first domain failure (OCP + LSP object composition).
/// Side effects of already executed preceding commands are not automatically rolled back by this command.
/// </summary>
public sealed class MacroBattleCommand : IBattleCommand, IEquatable<MacroBattleCommand>
{
    public const string CanonicalType = "Battle.Macro";

    private readonly ReadOnlyCollection<IBattleCommand> _commands;

    [JsonConstructor]
    public MacroBattleCommand(ShipId shipId, IReadOnlyList<IBattleCommand> commands)
    {
        ArgumentNullException.ThrowIfNull(commands);

        DomainResult<ReadOnlyCollection<IBattleCommand>> validated = ValidateAndCopy(shipId, commands);
        if (validated.IsFailure)
        {
            throw new ArgumentException(validated.Error.Message);
        }

        ShipId = shipId;
        _commands = validated.Value;
    }

    private MacroBattleCommand(ShipId shipId, ReadOnlyCollection<IBattleCommand> commands)
    {
        ShipId = shipId;
        _commands = commands;
    }

    public ShipId ShipId { get; }

    [JsonIgnore]
    public string CommandType => CanonicalType;

    public IReadOnlyList<IBattleCommand> Commands => _commands;

    public static DomainResult<MacroBattleCommand> Create(ShipId shipId, IEnumerable<IBattleCommand> commands)
    {
        ArgumentNullException.ThrowIfNull(commands);

        DomainResult<ReadOnlyCollection<IBattleCommand>> validated = ValidateAndCopy(shipId, commands);
        if (validated.IsFailure)
        {
            return DomainResult.Failure<MacroBattleCommand>(validated.Error);
        }

        return DomainResult.Success(new MacroBattleCommand(shipId, validated.Value));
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

    public bool Equals(MacroBattleCommand? other)
    {
        return other is not null
            && ShipId == other.ShipId
            && _commands.SequenceEqual(other._commands);
    }

    public override bool Equals(object? obj)
    {
        return Equals(obj as MacroBattleCommand);
    }

    public override int GetHashCode()
    {
        HashCode hash = new();
        hash.Add(ShipId);
        foreach (IBattleCommand command in _commands)
        {
            hash.Add(command);
        }

        return hash.ToHashCode();
    }

    private static DomainResult<ReadOnlyCollection<IBattleCommand>> ValidateAndCopy(
        ShipId shipId,
        IEnumerable<IBattleCommand> commands)
    {
        if (shipId.IsEmpty)
        {
            return DomainResult.Failure<ReadOnlyCollection<IBattleCommand>>(
                "Command.EmptyShipId",
                "ShipId cannot be empty.");
        }

        List<IBattleCommand> validated = [];
        foreach (IBattleCommand command in commands)
        {
            if (command is null)
            {
                return DomainResult.Failure<ReadOnlyCollection<IBattleCommand>>(
                    "Command.NullNestedCommand",
                    "MacroBattleCommand cannot contain null commands.");
            }

            if (command.ShipId != shipId)
            {
                return DomainResult.Failure<ReadOnlyCollection<IBattleCommand>>(
                    "Command.MismatchedShipId",
                    $"Nested command targets ship '{command.ShipId}', expected '{shipId}'.");
            }

            validated.Add(command);
        }

        if (validated.Count == 0)
        {
            return DomainResult.Failure<ReadOnlyCollection<IBattleCommand>>(
                "Command.EmptyMacro",
                "MacroBattleCommand must contain at least one nested command.");
        }

        return DomainResult.Success(Array.AsReadOnly(validated.ToArray()));
    }
}
