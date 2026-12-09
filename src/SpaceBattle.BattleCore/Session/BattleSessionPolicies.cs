using SpaceBattle.BattleCore.Damage;
using SpaceBattle.BattleCore.Extensions;
using SpaceBattle.BattleCore.Physics;
using SpaceBattle.BattleCore.Policies;
using SpaceBattle.BattleCore.Randomness;

namespace SpaceBattle.BattleCore.Session;

/// <summary>
/// Optional pluggable strategies and extension pipeline injected into <see cref="BattleSession"/> (DIP/OCP).
/// Unspecified members resolve to BattleCore's standard deterministic defaults.
/// </summary>
public sealed class BattleSessionPolicies
{
    public ICollisionDetector? CollisionDetector { get; init; }

    public IDamageModel? DamageModel { get; init; }

    public IVictoryConditionsPolicy? VictoryPolicy { get; init; }

    public ISensorVisibilityPolicy? SensorPolicy { get; init; }

    public IRuleExecutionPipeline? RulePipeline { get; init; }

    public IRandomSource? RandomSource { get; init; }
}
