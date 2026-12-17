using SpaceBattle.BattleCore.Extensions;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;
using SpaceBattle.Rules.Bus;

namespace SpaceBattle.Rules.Refueling;

/// <summary>
/// Rule plugin attaching <see cref="RefuelerAutopilot"/> to <see cref="RuleBus"/> without blocking ship maneuvers
/// and without modifying <c>SpaceBattle.BattleCore</c> or <c>FuelRulePlugin</c> (Flows 4.6, 4.7, HS-8; OCP + ISP).
/// </summary>
public sealed class RefuelerRulePlugin : IRulePlugin
{
    public const int DefaultPriority = 40;

    public static readonly RuleId DefaultRuleId = RuleId.Create("rules.refueler");

    private RefuelerRulePlugin(
        RuleId id,
        int priority,
        RefuelerAutopilot autopilot,
        RefuelerTickPhaseHook hook)
    {
        Id = id;
        Priority = priority;
        Autopilot = autopilot;
        Hook = hook;
    }

    public RuleId Id { get; }

    public int Priority { get; }

    public RefuelerAutopilot Autopilot { get; }

    public RefuelerTickPhaseHook Hook { get; }

    public IBattleActionInterceptor? ActionInterceptor => null;

    public ITickPhaseHook TickPhaseHook => Hook;

    public static DomainResult<RefuelerRulePlugin> Create(
        RefuelerAutopilot autopilot,
        RuleId? ruleId = null,
        int priority = DefaultPriority)
    {
        ArgumentNullException.ThrowIfNull(autopilot);

        if (ruleId is { IsEmpty: true })
        {
            return DomainResult.Failure<RefuelerRulePlugin>(
                "RefuelerRulePlugin.EmptyRuleId",
                "RuleId cannot be empty when specified.");
        }

        RuleId resolvedRuleId = ruleId ?? DefaultRuleId;
        RefuelerTickPhaseHook hook = new(autopilot);
        return DomainResult.Success(new RefuelerRulePlugin(resolvedRuleId, priority, autopilot, hook));
    }

    public RefuelingServiceMonitor CaptureMonitor(int tickNumber)
    {
        return Autopilot.CaptureMonitor(tickNumber);
    }
}
