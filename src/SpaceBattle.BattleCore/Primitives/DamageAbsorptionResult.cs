namespace SpaceBattle.BattleCore.Primitives;

/// <summary>
/// Immutable outcome of applying damage to a HitPoints pool.
/// </summary>
public readonly record struct DamageAbsorptionResult(HitPoints Remaining, int Absorbed, int Overflow);
