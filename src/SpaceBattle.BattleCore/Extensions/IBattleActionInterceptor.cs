namespace SpaceBattle.BattleCore.Extensions;

/// <summary>
/// Extension port enabling Context 4 rules to inspect and block ship commands
/// prior to state mutation and commit resource consumption only after confirmation (DIP/OCP).
/// </summary>
public interface IBattleActionInterceptor
{
    ActionInterceptionDecision BeforeAction(BattleActionContext context);

    void AfterActionCommitted(BattleActionContext context);
}
