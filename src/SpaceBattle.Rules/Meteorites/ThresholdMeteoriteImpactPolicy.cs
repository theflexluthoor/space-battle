using SpaceBattle.BattleCore.Entities;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.Rules.Meteorites;

/// <summary>
/// Threshold-based impact strategy (Flow 4.5):
/// impacts at or above <see cref="FatalImpactForceThreshold"/> immediately disable the ship by queuing lethal damage,
/// while lighter impacts deal damage proportional to <see cref="MeteoriteEntity.ImpactForce"/>.
/// </summary>
public sealed class ThresholdMeteoriteImpactPolicy : IMeteoriteImpactPolicy
{
    public const double DefaultFatalImpactForceThreshold = 80.0;
    public const double DefaultNonFatalDamageMultiplier = 0.5;

    private ThresholdMeteoriteImpactPolicy(
        double fatalImpactForceThreshold,
        double nonFatalDamageMultiplier,
        bool destroyMeteoriteOnShipImpact,
        bool destroyMeteoriteOnMissileImpact,
        double fatalDamageMultiplier)
    {
        FatalImpactForceThreshold = fatalImpactForceThreshold;
        NonFatalDamageMultiplier = nonFatalDamageMultiplier;
        DestroyMeteoriteOnShipImpact = destroyMeteoriteOnShipImpact;
        DestroyMeteoriteOnMissileImpact = destroyMeteoriteOnMissileImpact;
        FatalDamageMultiplier = fatalDamageMultiplier;
    }

    public double FatalImpactForceThreshold { get; }

    public double NonFatalDamageMultiplier { get; }

    public bool DestroyMeteoriteOnShipImpact { get; }

    public bool DestroyMeteoriteOnMissileImpact { get; }

    public double FatalDamageMultiplier { get; }

    public static ThresholdMeteoriteImpactPolicy CreateDefault()
    {
        return new ThresholdMeteoriteImpactPolicy(
            DefaultFatalImpactForceThreshold,
            DefaultNonFatalDamageMultiplier,
            destroyMeteoriteOnShipImpact: true,
            destroyMeteoriteOnMissileImpact: false,
            fatalDamageMultiplier: 1.0);
    }

    public static DomainResult<ThresholdMeteoriteImpactPolicy> Create(
        double fatalImpactForceThreshold,
        double nonFatalDamageMultiplier,
        bool destroyMeteoriteOnShipImpact = true,
        bool destroyMeteoriteOnMissileImpact = false,
        double fatalDamageMultiplier = 1.0)
    {
        if (!double.IsFinite(fatalImpactForceThreshold) || fatalImpactForceThreshold <= 0.0)
        {
            return DomainResult.Failure<ThresholdMeteoriteImpactPolicy>(
                "MeteoriteImpactPolicy.InvalidFatalThreshold",
                "Fatal impact force threshold must be a strictly positive finite number.");
        }

        if (!double.IsFinite(nonFatalDamageMultiplier) || nonFatalDamageMultiplier <= 0.0)
        {
            return DomainResult.Failure<ThresholdMeteoriteImpactPolicy>(
                "MeteoriteImpactPolicy.InvalidDamageMultiplier",
                "Non-fatal damage multiplier must be a strictly positive finite number.");
        }

        if (!double.IsFinite(fatalDamageMultiplier) || fatalDamageMultiplier < 1.0)
        {
            return DomainResult.Failure<ThresholdMeteoriteImpactPolicy>(
                "MeteoriteImpactPolicy.InvalidFatalDamageMultiplier",
                "Fatal damage multiplier must be a finite number greater than or equal to 1.0.");
        }

        return DomainResult.Success(new ThresholdMeteoriteImpactPolicy(
            fatalImpactForceThreshold,
            nonFatalDamageMultiplier,
            destroyMeteoriteOnShipImpact,
            destroyMeteoriteOnMissileImpact,
            fatalDamageMultiplier));
    }

    public MeteoriteShipImpactOutcome EvaluateShipImpact(MeteoriteEntity meteorite, SpaceShip ship)
    {
        ArgumentNullException.ThrowIfNull(meteorite);
        ArgumentNullException.ThrowIfNull(ship);

        bool isFatal = meteorite.ImpactForce >= FatalImpactForceThreshold;
        int rawDamage;
        if (isFatal)
        {
            double lethalDamage = ((double)ship.Shield.Current + ship.Hull.Current) * FatalDamageMultiplier;
            rawDamage = (int)Math.Clamp(Math.Ceiling(lethalDamage), 1.0, int.MaxValue);
        }
        else
        {
            double scaled = Math.Round(
                meteorite.ImpactForce * NonFatalDamageMultiplier,
                MidpointRounding.AwayFromZero);
            rawDamage = (int)Math.Clamp(scaled, 1.0, int.MaxValue);
        }

        return new MeteoriteShipImpactOutcome(isFatal, rawDamage, DestroyMeteoriteOnShipImpact);
    }

    public MeteoriteMissileImpactOutcome EvaluateMissileImpact(MeteoriteEntity meteorite)
    {
        ArgumentNullException.ThrowIfNull(meteorite);
        return new MeteoriteMissileImpactOutcome(DestroyMeteoriteOnMissileImpact);
    }
}
