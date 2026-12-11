using SpaceBattle.BattleCore.Extensions;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;
using SpaceBattle.Rules.Bus;

namespace SpaceBattle.Rules.Meteorites;

/// <summary>
/// Rule plugin attaching the meteorite cluster environment simulation to <see cref="RuleBus"/>
/// without modifying <c>SpaceBattle.BattleCore</c> (Flows 4.4, 4.5, 4.7; OCP + ISP).
/// </summary>
public sealed class MeteoriteRulePlugin : IRulePlugin
{
    public const int DefaultPriority = 30;

    public static readonly RuleId DefaultRuleId = RuleId.Create("rules.meteorites");

    private MeteoriteRulePlugin(
        RuleId id,
        int priority,
        MeteoriteCluster cluster,
        IMeteoriteSpawner spawner,
        IMeteoriteImpactPolicy impactPolicy,
        MeteoriteTickPhaseHook hook)
    {
        Id = id;
        Priority = priority;
        Cluster = cluster;
        Spawner = spawner;
        ImpactPolicy = impactPolicy;
        Hook = hook;
    }

    public RuleId Id { get; }

    public int Priority { get; }

    public MeteoriteCluster Cluster { get; }

    public IMeteoriteSpawner Spawner { get; }

    public IMeteoriteImpactPolicy ImpactPolicy { get; }

    public MeteoriteTickPhaseHook Hook { get; }

    public IBattleActionInterceptor? ActionInterceptor => null;

    public ITickPhaseHook TickPhaseHook => Hook;

    public static DomainResult<MeteoriteRulePlugin> Create(
        MeteoriteCluster cluster,
        IMeteoriteSpawner spawner,
        IMeteoriteImpactPolicy impactPolicy,
        RuleId? ruleId = null,
        int priority = DefaultPriority)
    {
        ArgumentNullException.ThrowIfNull(cluster);
        ArgumentNullException.ThrowIfNull(spawner);
        ArgumentNullException.ThrowIfNull(impactPolicy);

        if (ruleId is { IsEmpty: true })
        {
            return DomainResult.Failure<MeteoriteRulePlugin>(
                "MeteoriteRulePlugin.EmptyRuleId",
                "RuleId cannot be empty when specified.");
        }

        RuleId resolvedRuleId = ruleId ?? DefaultRuleId;
        MeteoriteTickPhaseHook hook = new(cluster, spawner, impactPolicy);
        return DomainResult.Success(new MeteoriteRulePlugin(
            resolvedRuleId,
            priority,
            cluster,
            spawner,
            impactPolicy,
            hook));
    }

    public CosmicHazardsRadar CaptureRadar(int tickNumber)
    {
        return Cluster.CaptureRadar(tickNumber);
    }
}
