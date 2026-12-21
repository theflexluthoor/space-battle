using System.Collections.Immutable;
using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.BattleCore.Randomness;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.Rules.Meteorites;

/// <summary>
/// Deterministic boundary spawner creating meteorites on one of the four sector edges
/// with strictly inward constant velocity vectors (Flow 4.4; Factory + Strategy, zero switch).
/// </summary>
public sealed class BoundaryMeteoriteSpawner : IMeteoriteSpawner
{
    private const double EdgeMarginFraction = 0.1;
    private const double EdgeUsableFraction = 0.8;
    private const double MaxInwardDeviationRadians = Math.PI / 4.0;

    private static readonly ImmutableArray<BoundaryEdge> Edges =
    [
        new(
            static (bounds, u) => Vector2D.Create(bounds.MinX, bounds.MinY + (u * bounds.Height)).Value,
            InwardBaseAngleRadians: 0.0),
        new(
            static (bounds, u) => Vector2D.Create(bounds.MaxX, bounds.MinY + (u * bounds.Height)).Value,
            InwardBaseAngleRadians: Math.PI),
        new(
            static (bounds, u) => Vector2D.Create(bounds.MinX + (u * bounds.Width), bounds.MinY).Value,
            InwardBaseAngleRadians: Math.PI / 2.0),
        new(
            static (bounds, u) => Vector2D.Create(bounds.MinX + (u * bounds.Width), bounds.MaxY).Value,
            InwardBaseAngleRadians: -Math.PI / 2.0),
    ];

    private BoundaryMeteoriteSpawner(MeteoriteSpawnConfig configuration)
    {
        Configuration = configuration;
    }

    public MeteoriteSpawnConfig Configuration { get; }

    public static DomainResult<BoundaryMeteoriteSpawner> Create(MeteoriteSpawnConfig configuration)
    {
        if (!configuration.IsInitialized)
        {
            return DomainResult.Failure<BoundaryMeteoriteSpawner>(
                "MeteoriteSpawner.UninitializedConfig",
                "MeteoriteSpawnConfig must be initialized.");
        }

        return DomainResult.Success(new BoundaryMeteoriteSpawner(configuration));
    }

    public bool ShouldSpawn(int tickNumber, int activeMeteoriteCount)
    {
        return tickNumber > 0
            && activeMeteoriteCount < Configuration.MaxActiveMeteorites
            && tickNumber % Configuration.SpawnIntervalTicks == 0;
    }

    public DomainResult<MeteoriteEntity> Spawn(
        MeteoriteId meteoriteId,
        SectorBounds sectorBounds,
        int tickNumber,
        IRandomSource randomSource,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(randomSource);
        ArgumentNullException.ThrowIfNull(timeProvider);

        if (meteoriteId.IsEmpty)
        {
            return DomainResult.Failure<MeteoriteEntity>(
                "MeteoriteSpawner.EmptyMeteoriteId",
                "MeteoriteId cannot be empty.");
        }

        if (!sectorBounds.IsInitialized)
        {
            return DomainResult.Failure<MeteoriteEntity>(
                "MeteoriteSpawner.InvalidSectorBounds",
                "SectorBounds must be initialized.");
        }

        if (tickNumber < 0)
        {
            return DomainResult.Failure<MeteoriteEntity>(
                "MeteoriteSpawner.NegativeTick",
                "Tick number cannot be negative.");
        }

        int edgeIndex = randomSource.NextInt(0, Edges.Length);
        BoundaryEdge edge = Edges[edgeIndex];

        double edgePositionFraction = EdgeMarginFraction + (EdgeUsableFraction * randomSource.NextDouble());
        Vector2D spawnPosition = edge.ResolvePoint(sectorBounds, edgePositionFraction);

        double deviation = ((randomSource.NextDouble() * 2.0) - 1.0) * MaxInwardDeviationRadians;
        double angleRadians = edge.InwardBaseAngleRadians + deviation;
        double speed = Interpolate(Configuration.MinSpeed, Configuration.MaxSpeed, randomSource.NextDouble());
        Vector2D velocity = Vector2D.Create(Math.Cos(angleRadians) * speed, Math.Sin(angleRadians) * speed).Value;

        double radius = Interpolate(Configuration.MinRadius, Configuration.MaxRadius, randomSource.NextDouble());
        double impactForce = Interpolate(
            Configuration.MinImpactForce,
            Configuration.MaxImpactForce,
            randomSource.NextDouble());

        return MeteoriteEntity.Create(
            meteoriteId,
            spawnPosition,
            velocity,
            radius,
            impactForce,
            tickNumber,
            timeProvider);
    }

    private static double Interpolate(double min, double max, double factor)
    {
        return min + ((max - min) * factor);
    }

    private readonly record struct BoundaryEdge(
        Func<SectorBounds, double, Vector2D> ResolvePoint,
        double InwardBaseAngleRadians);
}
