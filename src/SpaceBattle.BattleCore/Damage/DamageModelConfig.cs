using System.Text.Json.Serialization;

using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Damage;

/// <summary>
/// Immutable configuration for a battle damage model (Flow 3.9).
/// </summary>
[JsonConverter(typeof(DamageModelConfigJsonConverter))]
public readonly record struct DamageModelConfig
{
    public static readonly DamageModelConfig Standard = new(
        shieldMultiplier: 1.0,
        hullMultiplier: 1.0,
        shieldPenetrationRatio: 0.0);

    private DamageModelConfig(double shieldMultiplier, double hullMultiplier, double shieldPenetrationRatio)
    {
        ShieldMultiplier = shieldMultiplier;
        HullMultiplier = hullMultiplier;
        ShieldPenetrationRatio = shieldPenetrationRatio;
    }

    public double ShieldMultiplier { get; }

    public double HullMultiplier { get; }

    public double ShieldPenetrationRatio { get; }

    [JsonIgnore]
    public bool IsInitialized => ShieldMultiplier > 0.0 && HullMultiplier > 0.0;

    public static DomainResult<DamageModelConfig> Create(
        double shieldMultiplier,
        double hullMultiplier,
        double shieldPenetrationRatio = 0.0)
    {
        if (!double.IsFinite(shieldMultiplier) || shieldMultiplier <= 0.0)
        {
            return DomainResult.Failure<DamageModelConfig>(
                "DamageModelConfig.InvalidShieldMultiplier",
                "ShieldMultiplier must be a finite positive number.");
        }

        if (!double.IsFinite(hullMultiplier) || hullMultiplier <= 0.0)
        {
            return DomainResult.Failure<DamageModelConfig>(
                "DamageModelConfig.InvalidHullMultiplier",
                "HullMultiplier must be a finite positive number.");
        }

        if (!double.IsFinite(shieldPenetrationRatio) || shieldPenetrationRatio < 0.0 || shieldPenetrationRatio > 1.0)
        {
            return DomainResult.Failure<DamageModelConfig>(
                "DamageModelConfig.InvalidShieldPenetrationRatio",
                "ShieldPenetrationRatio must be a finite number within [0, 1].");
        }

        return DomainResult.Success(new DamageModelConfig(
            shieldMultiplier,
            hullMultiplier,
            shieldPenetrationRatio));
    }
}
