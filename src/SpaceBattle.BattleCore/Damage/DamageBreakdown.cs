using System.Text.Json.Serialization;

namespace SpaceBattle.BattleCore.Damage;

/// <summary>
/// Immutable split of incoming damage into shield and hull components (Flow 3.9).
/// </summary>
public readonly record struct DamageBreakdown(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] int ShieldDamage,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] int HullDamage,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] int RawDamage);
