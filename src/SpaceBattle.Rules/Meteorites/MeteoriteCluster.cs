using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;

using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.BattleCore.Randomness;
using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.Rules.Meteorites;

/// <summary>
/// Aggregate root managing active meteorites in deterministic canonical <see cref="MeteoriteId"/> order
/// (Flows 4.4, 4.5).
/// </summary>
public sealed class MeteoriteCluster
{
    private const uint DeterministicIdPrefix = 0x4D455445u;

    private readonly List<MeteoriteEntity> _activeMeteorites = [];
    private readonly Dictionary<MeteoriteId, MeteoriteEntity> _activeMeteoritesById = [];
    private readonly List<IDomainEvent> _domainEvents = [];
    private readonly TimeProvider _timeProvider;
    private ulong _spawnSequence;

    public MeteoriteCluster(TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        _timeProvider = timeProvider;
    }

    public IReadOnlyList<MeteoriteEntity> ActiveMeteorites => Array.AsReadOnly(_activeMeteorites.ToArray());

    public int ActiveCount => _activeMeteorites.Count;

    [JsonIgnore]
    public IReadOnlyList<IDomainEvent> DomainEvents => Array.AsReadOnly(_domainEvents.ToArray());

    public DomainResult AddMeteorite(MeteoriteEntity meteorite)
    {
        ArgumentNullException.ThrowIfNull(meteorite);

        if (!meteorite.IsActive)
        {
            return DomainResult.Failure(
                "MeteoriteCluster.InactiveMeteorite",
                $"Cannot add inactive meteorite '{meteorite.Id}' to the cluster.");
        }

        if (!_activeMeteoritesById.TryAdd(meteorite.Id, meteorite))
        {
            return DomainResult.Failure(
                "MeteoriteCluster.DuplicateMeteoriteId",
                $"Meteorite '{meteorite.Id}' is already active in the cluster.");
        }

        _activeMeteorites.Add(meteorite);
        _activeMeteorites.Sort(static (left, right) => left.Id.CompareTo(right.Id));

        _domainEvents.Add(new MeteoriteSpawnedEvent(
            Guid.NewGuid(),
            _timeProvider.GetUtcNow(),
            meteorite.Id,
            meteorite.SpawnedAtTick,
            meteorite.Position,
            meteorite.Velocity,
            meteorite.Radius,
            meteorite.ImpactForce));

        return DomainResult.Success();
    }

    public DomainResult<MeteoriteEntity?> TrySpawn(
        IMeteoriteSpawner spawner,
        SectorBounds sectorBounds,
        int tickNumber,
        IRandomSource randomSource)
    {
        ArgumentNullException.ThrowIfNull(spawner);
        ArgumentNullException.ThrowIfNull(randomSource);

        if (!sectorBounds.IsInitialized)
        {
            return DomainResult.Failure<MeteoriteEntity?>(
                "MeteoriteCluster.InvalidSectorBounds",
                "SectorBounds must be initialized.");
        }

        if (tickNumber < 0)
        {
            return DomainResult.Failure<MeteoriteEntity?>(
                "MeteoriteCluster.NegativeTick",
                "Tick number cannot be negative.");
        }

        if (!spawner.ShouldSpawn(tickNumber, _activeMeteorites.Count))
        {
            return DomainResult.Success<MeteoriteEntity?>(null);
        }

        MeteoriteId meteoriteId = NextDeterministicMeteoriteId(tickNumber);
        DomainResult<MeteoriteEntity> spawned = spawner.Spawn(
            meteoriteId,
            sectorBounds,
            tickNumber,
            randomSource,
            _timeProvider);

        if (spawned.IsFailure)
        {
            return DomainResult.Failure<MeteoriteEntity?>(spawned.Error);
        }

        DomainResult added = AddMeteorite(spawned.Value);
        if (added.IsFailure)
        {
            return DomainResult.Failure<MeteoriteEntity?>(added.Error);
        }

        return DomainResult.Success<MeteoriteEntity?>(spawned.Value);
    }

    public IReadOnlyList<MeteoriteTickTrajectory> AdvanceAll()
    {
        MeteoriteTickTrajectory[] trajectories = new MeteoriteTickTrajectory[_activeMeteorites.Count];

        for (int i = 0; i < _activeMeteorites.Count; i++)
        {
            MeteoriteEntity meteorite = _activeMeteorites[i];
            Vector2D startPosition = meteorite.Position;
            _ = meteorite.Advance();
            DrainEntityEvents(meteorite);
            trajectories[i] = new MeteoriteTickTrajectory(
                meteorite.Id,
                meteorite.CreateSweptCircle(startPosition));
        }

        return trajectories;
    }

    public bool TryGetActive(MeteoriteId meteoriteId, [NotNullWhen(true)] out MeteoriteEntity? meteorite)
    {
        return _activeMeteoritesById.TryGetValue(meteoriteId, out meteorite);
    }

    public DomainResult DeactivateMeteorite(MeteoriteId meteoriteId, MeteoriteDeactivationReason reason)
    {
        if (!_activeMeteoritesById.TryGetValue(meteoriteId, out MeteoriteEntity? meteorite))
        {
            return DomainResult.Failure(
                "MeteoriteCluster.MeteoriteNotFound",
                $"Meteorite '{meteoriteId}' is not active in the cluster.");
        }

        DomainResult deactivation = meteorite.Deactivate(reason);
        if (deactivation.IsFailure)
        {
            return deactivation;
        }

        DrainEntityEvents(meteorite);
        _ = _activeMeteoritesById.Remove(meteoriteId);
        _ = _activeMeteorites.Remove(meteorite);
        return DomainResult.Success();
    }

    public DomainResult<int> DeactivateOutOfBounds(SectorBounds sectorBounds)
    {
        if (!sectorBounds.IsInitialized)
        {
            return DomainResult.Failure<int>(
                "MeteoriteCluster.InvalidSectorBounds",
                "SectorBounds must be initialized.");
        }

        List<MeteoriteEntity> outOfBounds = [];
        for (int i = 0; i < _activeMeteorites.Count; i++)
        {
            MeteoriteEntity meteorite = _activeMeteorites[i];
            if (!sectorBounds.Contains(meteorite.Position))
            {
                outOfBounds.Add(meteorite);
            }
        }

        for (int i = 0; i < outOfBounds.Count; i++)
        {
            MeteoriteEntity meteorite = outOfBounds[i];
            _ = meteorite.Deactivate(MeteoriteDeactivationReason.OutOfBounds);
            DrainEntityEvents(meteorite);
            _ = _activeMeteoritesById.Remove(meteorite.Id);
            _ = _activeMeteorites.Remove(meteorite);
        }

        return DomainResult.Success(outOfBounds.Count);
    }

    public CosmicHazardsRadar CaptureRadar(int tickNumber)
    {
        return CosmicHazardsRadar.Capture(this, tickNumber);
    }

    public void ClearDomainEvents()
    {
        _domainEvents.Clear();
    }

    private MeteoriteId NextDeterministicMeteoriteId(int tickNumber)
    {
        _spawnSequence++;
        Span<byte> bytes = stackalloc byte[16];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes[..4], DeterministicIdPrefix);
        BinaryPrimitives.WriteInt32LittleEndian(bytes[4..8], tickNumber);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes[8..16], _spawnSequence);
        return MeteoriteId.From(new Guid(bytes));
    }

    private void DrainEntityEvents(MeteoriteEntity meteorite)
    {
        IReadOnlyList<IDomainEvent> events = meteorite.DomainEvents;
        for (int i = 0; i < events.Count; i++)
        {
            _domainEvents.Add(events[i]);
        }

        meteorite.ClearDomainEvents();
    }
}
