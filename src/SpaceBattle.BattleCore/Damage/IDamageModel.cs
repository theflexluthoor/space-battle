using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Damage;

/// <summary>
/// Domain service strategy computing shield and hull damage distribution for a hit (Flow 3.9).
/// </summary>
public interface IDamageModel
{
    DamageModelConfig Configuration { get; }

    IReadOnlyList<IDomainEvent> DomainEvents { get; }

    DomainResult Configure(DamageModelConfig configuration);

    DomainResult<DamageBreakdown> CalculateDamage(int rawDamage, HitPoints currentShield);

    void ClearDomainEvents();
}
