namespace SpaceBattle.BattleCore.Abstractions;

/// <summary>
/// Port abstracting Context 1 (Bot Admission / Client Agent) command generation for a fleet.
/// </summary>
public interface IBotCommandSource
{
    IReadOnlyList<IBattleCommand> GetCommands(BotDecisionContext context);
}
