using System.Text.Json.Serialization;
using SpaceBattle.BattleCore.Abstractions;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Commands;

/// <summary>
/// Null Object battle command performing no action; supports O(1) command cancellation via BridgeCommand.
/// </summary>
public sealed record NullBattleCommand : IBattleCommand
{
    public const string CanonicalType = "Battle.NoOp";

    [JsonConstructor]
    public NullBattleCommand(ShipId shipId)
    {
        if (shipId.IsEmpty)
        {
            throw new ArgumentException("ShipId cannot be empty.", nameof(shipId));
        }

        ShipId = shipId;
    }

    private NullBattleCommand(ShipId shipId, bool validated)
    {
        _ = validated;
        ShipId = shipId;
    }

    public ShipId ShipId { get; }

    [JsonIgnore]
    public string CommandType => CanonicalType;

    public static DomainResult<NullBattleCommand> Create(ShipId shipId)
    {
        if (shipId.IsEmpty)
        {
            return DomainResult.Failure<NullBattleCommand>("Command.EmptyShipId", "ShipId cannot be empty.");
        }

        return DomainResult.Success(new NullBattleCommand(shipId, validated: true));
    }

    public DomainResult Execute(IBattleCommandContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return DomainResult.Success();
    }
}
