using System.Text.Json.Serialization;

using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Primitives;

/// <summary>
/// Immutable non-negative health or shield pool enforcing 0 &lt;= Current &lt;= Maximum.
/// </summary>
[JsonConverter(typeof(HitPointsJsonConverter))]
public readonly record struct HitPoints
{
    private HitPoints(int current, int maximum)
    {
        Current = current;
        Maximum = maximum;
    }

    public int Current { get; }

    public int Maximum { get; }

    [JsonIgnore]
    public bool IsDepleted => Current == 0;

    [JsonIgnore]
    public bool IsFull => Current == Maximum;

    public static DomainResult<HitPoints> Create(int current, int maximum)
    {
        if (maximum < 0)
        {
            return DomainResult.Failure<HitPoints>(
                "HitPoints.NegativeMaximum",
                "Maximum hit points cannot be negative.");
        }

        if (current < 0)
        {
            return DomainResult.Failure<HitPoints>(
                "HitPoints.NegativeCurrent",
                "Current hit points cannot be negative.");
        }

        if (current > maximum)
        {
            return DomainResult.Failure<HitPoints>(
                "HitPoints.CurrentExceedsMaximum",
                "Current hit points cannot exceed maximum hit points.");
        }

        return DomainResult.Success(new HitPoints(current, maximum));
    }

    public static DomainResult<HitPoints> Full(int maximum)
    {
        return Create(maximum, maximum);
    }

    public DomainResult<DamageAbsorptionResult> ApplyDamage(int amount)
    {
        if (amount < 0)
        {
            return DomainResult.Failure<DamageAbsorptionResult>(
                "HitPoints.NegativeDamage",
                "Damage amount cannot be negative.");
        }

        int absorbed = System.Math.Min(Current, amount);
        int overflow = amount - absorbed;
        HitPoints remaining = new(Current - absorbed, Maximum);

        return DomainResult.Success(new DamageAbsorptionResult(remaining, absorbed, overflow));
    }

    public DomainResult<HitPoints> Restore(int amount)
    {
        if (amount < 0)
        {
            return DomainResult.Failure<HitPoints>(
                "HitPoints.NegativeRestore",
                "Restore amount cannot be negative.");
        }

        int updated = Current > Maximum - amount ? Maximum : Current + amount;
        return DomainResult.Success(new HitPoints(updated, Maximum));
    }
}
