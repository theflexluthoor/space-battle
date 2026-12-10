namespace SpaceBattle.Rules.Bus;

/// <summary>
/// Execution stage recorded in <see cref="RuleBusExecutionLog"/>.
/// </summary>
public enum RuleExecutionStage
{
    BeforeAction = 0,
    AfterActionCommitted = 1,
    TickPhase = 2,
}
