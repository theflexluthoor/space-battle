using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.Tournament.Persistence;

/// <summary>
/// Boundary port to Context 2/3 querying whether a player currently participates in an active battle (Flow 5.3).
/// </summary>
public interface IActiveBattleChecker
{
    bool HasActiveBattle(PlayerId playerId);
}
