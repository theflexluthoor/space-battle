using System.Text.Json.Serialization;
using SpaceBattle.BattleCore.Commands;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Abstractions;

/// <summary>
/// Command contract issued to control a ship during a battle tick (Flows 3.2–3.4).
/// Arbitrary decorators and wrappers may implement this interface for in-memory execution,
/// whereas persistent queues and snapshots accept only the closed <see cref="JsonDerivedTypeAttribute"/>
/// set validated by <see cref="BattleCommandSerialization.ValidateSerializable"/> (recursively for <see cref="MacroBattleCommand"/>).
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
[JsonDerivedType(typeof(MoveShipCommand), MoveShipCommand.CanonicalType)]
[JsonDerivedType(typeof(RotateShipCommand), RotateShipCommand.CanonicalType)]
[JsonDerivedType(typeof(LaunchMissileCommand), LaunchMissileCommand.CanonicalType)]
[JsonDerivedType(typeof(NullBattleCommand), NullBattleCommand.CanonicalType)]
[JsonDerivedType(typeof(MacroBattleCommand), MacroBattleCommand.CanonicalType)]
public interface IBattleCommand
{
    ShipId ShipId { get; }

    [JsonIgnore]
    string CommandType { get; }

    DomainResult Execute(IBattleCommandContext context);
}
