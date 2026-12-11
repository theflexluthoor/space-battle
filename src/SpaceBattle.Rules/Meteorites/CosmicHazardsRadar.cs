using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;

using SpaceBattle.Contracts.Results;

namespace SpaceBattle.Rules.Meteorites;

/// <summary>
/// Immutable canonically ordered Read Model capturing active cosmic meteorite hazards in the battle sector
/// (Flow 4.4; Context 6 telemetry support).
/// </summary>
[JsonConverter(typeof(CosmicHazardsRadarJsonConverter))]
public sealed record CosmicHazardsRadar
{
    private readonly ReadOnlyCollection<MeteoriteTelemetry> _activeMeteorites;
    private readonly Dictionary<MeteoriteId, MeteoriteTelemetry> _meteoritesById;

    private CosmicHazardsRadar(
        int tickNumber,
        MeteoriteTelemetry[] activeMeteorites,
        Dictionary<MeteoriteId, MeteoriteTelemetry> meteoritesById)
    {
        TickNumber = tickNumber;
        _activeMeteorites = Array.AsReadOnly(activeMeteorites);
        _meteoritesById = meteoritesById;
    }

    public int TickNumber { get; }

    public IReadOnlyList<MeteoriteTelemetry> ActiveMeteorites => _activeMeteorites;

    [JsonIgnore]
    public int ActiveHazardCount => _activeMeteorites.Count;

    [JsonIgnore]
    public bool HasActiveHazards => _activeMeteorites.Count > 0;

    public static CosmicHazardsRadar Capture(MeteoriteCluster cluster, int tickNumber)
    {
        ArgumentNullException.ThrowIfNull(cluster);

        if (tickNumber < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(tickNumber),
                tickNumber,
                "Tick number cannot be negative.");
        }

        IReadOnlyList<MeteoriteEntity> active = cluster.ActiveMeteorites;
        MeteoriteTelemetry[] snapshots = new MeteoriteTelemetry[active.Count];
        Dictionary<MeteoriteId, MeteoriteTelemetry> lookup = new(active.Count);

        for (int i = 0; i < active.Count; i++)
        {
            MeteoriteTelemetry telemetry = active[i].ToTelemetry();
            snapshots[i] = telemetry;
            lookup.Add(telemetry.MeteoriteId, telemetry);
        }

        return new CosmicHazardsRadar(tickNumber, snapshots, lookup);
    }

    internal static DomainResult<CosmicHazardsRadar> Restore(
        int tickNumber,
        IReadOnlyList<MeteoriteTelemetry>? activeMeteorites)
    {
        if (tickNumber < 0)
        {
            return DomainResult.Failure<CosmicHazardsRadar>(
                "CosmicHazardsRadar.NegativeTick",
                "Tick number cannot be negative.");
        }

        if (activeMeteorites is null)
        {
            return DomainResult.Failure<CosmicHazardsRadar>(
                "CosmicHazardsRadar.NullMeteorites",
                "ActiveMeteorites collection cannot be null.");
        }

        Dictionary<MeteoriteId, MeteoriteTelemetry> lookup = new(activeMeteorites.Count);
        for (int i = 0; i < activeMeteorites.Count; i++)
        {
            MeteoriteTelemetry? entry = activeMeteorites[i];
            if (entry is null)
            {
                return DomainResult.Failure<CosmicHazardsRadar>(
                    "CosmicHazardsRadar.NullMeteoriteEntry",
                    "ActiveMeteorites cannot contain null elements.");
            }

            if (!lookup.TryAdd(entry.MeteoriteId, entry))
            {
                return DomainResult.Failure<CosmicHazardsRadar>(
                    "CosmicHazardsRadar.DuplicateMeteoriteId",
                    $"Duplicate meteorite '{entry.MeteoriteId}' in CosmicHazardsRadar.");
            }
        }

        MeteoriteTelemetry[] ordered = lookup.Values
            .OrderBy(static entry => entry.MeteoriteId)
            .ToArray();

        return DomainResult.Success(new CosmicHazardsRadar(tickNumber, ordered, lookup));
    }

    public bool TryGetMeteorite(MeteoriteId meteoriteId, [NotNullWhen(true)] out MeteoriteTelemetry? telemetry)
    {
        return _meteoritesById.TryGetValue(meteoriteId, out telemetry);
    }
}
