using System.Text.Json.Serialization;
using SpaceBattle.BattleCore.Commands;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Abstractions;

/// <summary>
/// Polymorphic serializable command issued to control a ship during a battle tick (Flows 3.2–3.4).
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
