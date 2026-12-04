using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Abstractions;

/// <summary>
/// Polymorphic serializable command issued to control a ship during a battle tick (Flows 3.2-3.4).
/// </summary>
public interface IBattleCommand
{
    ShipId ShipId { get; }

    string CommandType { get; }

    DomainResult Execute(IBattleCommandContext context);
}
