using System.Text.Json.Serialization;

using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Primitives;

/// <summary>
/// Immutable outcome of applying damage to a HitPoints pool.
/// </summary>
[JsonConverter(typeof(DamageAbsorptionResultJsonConverter))]
public readonly record struct DamageAbsorptionResult
{
    internal DamageAbsorptionResult(HitPoints remaining, int absorbed, int overflow)
    {
        Remaining = remaining;
        Absorbed = absorbed;
        Overflow = overflow;
    }

    public HitPoints Remaining { get; }

    public int Absorbed { get; }

    public int Overflow { get; }

    public static DomainResult<DamageAbsorptionResult> Create(HitPoints remaining, int absorbed, int overflow)
    {
        if (absorbed < 0)
        {
            return DomainResult.Failure<DamageAbsorptionResult>(
                "DamageAbsorptionResult.NegativeAbsorbed",
                "Absorbed damage cannot be negative.");
        }

        if (overflow < 0)
        {
            return DomainResult.Failure<DamageAbsorptionResult>(
                "DamageAbsorptionResult.NegativeOverflow",
                "Overflow damage cannot be negative.");
        }

        if (overflow > 0 && !remaining.IsDepleted)
        {
            return DomainResult.Failure<DamageAbsorptionResult>(
                "DamageAbsorptionResult.OverflowWithRemainingPool",
                "Overflow damage can only occur when the hit points pool is depleted.");
        }

        return DomainResult.Success(new DamageAbsorptionResult(remaining, absorbed, overflow));
    }
}
