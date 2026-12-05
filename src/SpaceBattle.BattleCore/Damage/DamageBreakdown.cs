namespace SpaceBattle.BattleCore.Damage;

/// <summary>
/// Immutable split of incoming damage into shield and hull components (Flow 3.9).
/// </summary>
public readonly record struct DamageBreakdown(int ShieldDamage, int HullDamage, int RawDamage);
