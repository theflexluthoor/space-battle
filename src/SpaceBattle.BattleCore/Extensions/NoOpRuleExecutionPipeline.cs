namespace SpaceBattle.BattleCore.Extensions;

/// <summary>
/// Null Object implementation of <see cref="IRuleExecutionPipeline"/> allowing BattleCore
/// to execute autonomously without any Context 4 rules attached (OCP + Null Object).
/// </summary>
public sealed class NoOpRuleExecutionPipeline : IRuleExecutionPipeline
{
    public ActionInterceptionDecision BeforeAction(BattleActionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return ActionInterceptionDecision.Allow();
    }

    public void AfterActionCommitted(BattleActionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
    }

    public void OnTickPhase(ITickPhaseContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
    }
}
