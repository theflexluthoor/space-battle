namespace SpaceBattle.Rules.Bus;

/// <summary>
/// Outcome of an individual rule plugin invocation recorded in <see cref="RuleBusExecutionLog"/>.
/// </summary>
public enum RuleExecutionOutcome
{
    Allowed = 0,
    Blocked = 1,
    Committed = 2,
    Executed = 3,
}
