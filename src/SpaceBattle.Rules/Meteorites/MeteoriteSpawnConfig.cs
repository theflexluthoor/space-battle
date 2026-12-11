using System.Text.Json.Serialization;

using SpaceBattle.Contracts.Results;

namespace SpaceBattle.Rules.Meteorites;

/// <summary>
/// Immutable configuration controlling periodic meteorite spawning on sector boundaries (Flow 4.4).
/// </summary>
[JsonConverter(typeof(MeteoriteSpawnConfigJsonConverter))]
public readonly record struct MeteoriteSpawnConfig
{
    public static readonly MeteoriteSpawnConfig Standard = new(
        spawnIntervalTicks: 3,
        maxActiveMeteorites: 6,
        minSpeed: 3.0,
        maxSpeed: 8.0,
        minRadius: 1.5,
        maxRadius: 4.0,
        minImpactForce: 20.0,
        maxImpactForce: 120.0,
        isInitialized: true);

    private MeteoriteSpawnConfig(
        int spawnIntervalTicks,
        int maxActiveMeteorites,
        double minSpeed,
        double maxSpeed,
        double minRadius,
        double maxRadius,
        double minImpactForce,
        double maxImpactForce,
        bool isInitialized)
    {
        SpawnIntervalTicks = spawnIntervalTicks;
        MaxActiveMeteorites = maxActiveMeteorites;
        MinSpeed = minSpeed;
        MaxSpeed = maxSpeed;
        MinRadius = minRadius;
        MaxRadius = maxRadius;
        MinImpactForce = minImpactForce;
        MaxImpactForce = maxImpactForce;
        IsInitialized = isInitialized;
    }

    public int SpawnIntervalTicks { get; }

    public int MaxActiveMeteorites { get; }

    public double MinSpeed { get; }

    public double MaxSpeed { get; }

    public double MinRadius { get; }

    public double MaxRadius { get; }

    public double MinImpactForce { get; }

    public double MaxImpactForce { get; }

    public bool IsInitialized { get; }

    public static DomainResult<MeteoriteSpawnConfig> Create(
        int spawnIntervalTicks,
        int maxActiveMeteorites,
        double minSpeed,
        double maxSpeed,
        double minRadius,
        double maxRadius,
        double minImpactForce,
        double maxImpactForce)
    {
        if (spawnIntervalTicks <= 0)
        {
            return DomainResult.Failure<MeteoriteSpawnConfig>(
                "MeteoriteSpawnConfig.InvalidSpawnInterval",
                "Spawn interval in ticks must be strictly positive.");
        }

        if (maxActiveMeteorites <= 0)
        {
            return DomainResult.Failure<MeteoriteSpawnConfig>(
                "MeteoriteSpawnConfig.InvalidMaxActiveMeteorites",
                "Maximum active meteorites count must be strictly positive.");
        }

        if (!double.IsFinite(minSpeed) || !double.IsFinite(maxSpeed) || minSpeed <= 0.0 || maxSpeed < minSpeed)
        {
            return DomainResult.Failure<MeteoriteSpawnConfig>(
                "MeteoriteSpawnConfig.InvalidSpeedRange",
                "Meteorite speed bounds must be finite, strictly positive, and satisfy MinSpeed <= MaxSpeed.");
        }

        if (!double.IsFinite(minRadius) || !double.IsFinite(maxRadius) || minRadius <= 0.0 || maxRadius < minRadius)
        {
            return DomainResult.Failure<MeteoriteSpawnConfig>(
                "MeteoriteSpawnConfig.InvalidRadiusRange",
                "Meteorite radius bounds must be finite, strictly positive, and satisfy MinRadius <= MaxRadius.");
        }

        if (!double.IsFinite(minImpactForce)
            || !double.IsFinite(maxImpactForce)
            || minImpactForce <= 0.0
            || maxImpactForce < minImpactForce)
        {
            return DomainResult.Failure<MeteoriteSpawnConfig>(
                "MeteoriteSpawnConfig.InvalidImpactForceRange",
                "Meteorite impact force bounds must be finite, strictly positive, and satisfy MinImpactForce <= MaxImpactForce.");
        }

        return DomainResult.Success(new MeteoriteSpawnConfig(
            spawnIntervalTicks,
            maxActiveMeteorites,
            minSpeed,
            maxSpeed,
            minRadius,
            maxRadius,
            minImpactForce,
            maxImpactForce,
            isInitialized: true));
    }
}
