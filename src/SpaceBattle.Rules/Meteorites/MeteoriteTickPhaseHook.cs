using SpaceBattle.BattleCore.Entities;
using SpaceBattle.BattleCore.Extensions;
using SpaceBattle.BattleCore.Physics;
using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.Rules.Meteorites;

/// <summary>
/// Tick phase hook driving meteorite boundary spawning, constant-velocity movement,
/// continuous collision detection (reusing <see cref="ICollisionDetector"/>), batched ship damage,
/// missile interception in unified global chronological <c>TimeOfImpact</c> order, and out-of-bounds cleanup
/// (Flows 4.4, 4.5; OCP + Composition + Polymorphic Dispatch, zero switch).
/// </summary>
public sealed class MeteoriteTickPhaseHook : ITickPhaseHook
{
    private readonly MeteoriteCluster _cluster;
    private readonly IMeteoriteSpawner _spawner;
    private readonly IMeteoriteImpactPolicy _impactPolicy;
    private readonly Dictionary<TickPhase, Action<ITickPhaseContext>> _phaseHandlers;
    private readonly List<MeteoriteTickTrajectory> _currentTickTrajectories = [];

    public MeteoriteTickPhaseHook(
        MeteoriteCluster cluster,
        IMeteoriteSpawner spawner,
        IMeteoriteImpactPolicy impactPolicy)
    {
        ArgumentNullException.ThrowIfNull(cluster);
        ArgumentNullException.ThrowIfNull(spawner);
        ArgumentNullException.ThrowIfNull(impactPolicy);

        _cluster = cluster;
        _spawner = spawner;
        _impactPolicy = impactPolicy;
        _phaseHandlers = new Dictionary<TickPhase, Action<ITickPhaseContext>>
        {
            [TickPhase.TickStart] = HandleTickStart,
            [TickPhase.EnvironmentMovement] = HandleEnvironmentMovement,
            [TickPhase.CollisionResolution] = HandleCollisionResolution,
        };
    }

    public void OnTickPhase(ITickPhaseContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (_phaseHandlers.TryGetValue(context.Phase, out Action<ITickPhaseContext>? handler))
        {
            handler(context);
        }
    }

    private void HandleTickStart(ITickPhaseContext context)
    {
        _currentTickTrajectories.Clear();
        _ = _cluster.TrySpawn(_spawner, context.SectorBounds, context.TickNumber, context.RandomSource);
        DrainClusterEvents(context);
    }

    private void HandleEnvironmentMovement(ITickPhaseContext context)
    {
        _currentTickTrajectories.Clear();
        IReadOnlyList<MeteoriteTickTrajectory> trajectories = _cluster.AdvanceAll();
        for (int i = 0; i < trajectories.Count; i++)
        {
            _currentTickTrajectories.Add(trajectories[i]);
        }

        DrainClusterEvents(context);
    }

    private void HandleCollisionResolution(ITickPhaseContext context)
    {
        if (_currentTickTrajectories.Count == 0)
        {
            return;
        }

        Dictionary<ShipId, SpaceShip> shipsById = BuildShipLookup(context.Fleets);
        HashSet<MissileId> interceptedMissiles = [];
        List<ICollisionCandidate> candidates = [];

        for (int i = 0; i < _currentTickTrajectories.Count; i++)
        {
            MeteoriteTickTrajectory trajectory = _currentTickTrajectories[i];
            if (!_cluster.TryGetActive(trajectory.MeteoriteId, out MeteoriteEntity? meteorite))
            {
                continue;
            }

            CollectMeteoriteCandidates(context, meteorite, trajectory.Sweep, candidates);
        }

        if (candidates.Count > 1)
        {
            candidates.Sort(CompareCandidates);
        }

        for (int c = 0; c < candidates.Count; c++)
        {
            ICollisionCandidate candidate = candidates[c];
            if (!candidate.Meteorite.IsActive)
            {
                continue;
            }

            candidate.Apply(context, _cluster, _impactPolicy, interceptedMissiles, shipsById);
        }

        _ = _cluster.DeactivateOutOfBounds(context.SectorBounds);
        DrainClusterEvents(context);
        _currentTickTrajectories.Clear();
    }

    private static void CollectMeteoriteCandidates(
        ITickPhaseContext context,
        MeteoriteEntity meteorite,
        SweptCircle meteoriteSweep,
        List<ICollisionCandidate> candidates)
    {
        IReadOnlyList<MissileTickTrajectory> missiles = context.MissileTrajectories;
        for (int m = 0; m < missiles.Count; m++)
        {
            MissileTickTrajectory missileTrajectory = missiles[m];
            CollisionResult hit = context.CollisionDetector.Detect(meteoriteSweep, missileTrajectory.Sweep);
            if (hit.HasCollided
                && (!context.TryGetScheduledMissileImpactTime(missileTrajectory.MissileId, out double shipImpactTime)
                    || hit.TimeOfImpact <= shipImpactTime))
            {
                candidates.Add(new MissileCollisionCandidate(meteorite, missileTrajectory, hit));
            }
        }

        IReadOnlyList<ShipTickTrajectory> shipTrajectories = context.ShipTrajectories;
        for (int s = 0; s < shipTrajectories.Count; s++)
        {
            ShipTickTrajectory shipTrajectory = shipTrajectories[s];
            CollisionResult hit = context.CollisionDetector.Detect(meteoriteSweep, shipTrajectory.Sweep);
            if (hit.HasCollided)
            {
                candidates.Add(new ShipCollisionCandidate(meteorite, shipTrajectory, hit));
            }
        }
    }

    private void DrainClusterEvents(ITickPhaseContext context)
    {
        IReadOnlyList<IDomainEvent> events = _cluster.DomainEvents;
        for (int i = 0; i < events.Count; i++)
        {
            context.RecordDomainEvent(events[i]);
        }

        _cluster.ClearDomainEvents();
    }

    private static Dictionary<ShipId, SpaceShip> BuildShipLookup(IReadOnlyList<FleetAggregate> fleets)
    {
        Dictionary<ShipId, SpaceShip> shipsById = [];
        for (int f = 0; f < fleets.Count; f++)
        {
            FleetAggregate fleet = fleets[f];
            for (int s = 0; s < fleet.Ships.Count; s++)
            {
                SpaceShip ship = fleet.Ships[s];
                shipsById[ship.Id] = ship;
            }
        }

        return shipsById;
    }

    private static int CompareCandidates(ICollisionCandidate left, ICollisionCandidate right)
    {
        int timeComparison = left.TimeOfImpact.CompareTo(right.TimeOfImpact);
        if (timeComparison != 0)
        {
            return timeComparison;
        }

        int kindComparison = left.TieBreakKind.CompareTo(right.TieBreakKind);
        if (kindComparison != 0)
        {
            return kindComparison;
        }

        int meteoriteComparison = left.Meteorite.Id.CompareTo(right.Meteorite.Id);
        return meteoriteComparison != 0
            ? meteoriteComparison
            : left.TargetId.CompareTo(right.TargetId);
    }

    private interface ICollisionCandidate
    {
        MeteoriteEntity Meteorite { get; }

        double TimeOfImpact { get; }

        int TieBreakKind { get; }

        Guid TargetId { get; }

        void Apply(
            ITickPhaseContext context,
            MeteoriteCluster cluster,
            IMeteoriteImpactPolicy impactPolicy,
            HashSet<MissileId> interceptedMissiles,
            Dictionary<ShipId, SpaceShip> shipsById);
    }

    private sealed class MissileCollisionCandidate(
        MeteoriteEntity meteorite,
        MissileTickTrajectory trajectory,
        CollisionResult hit) : ICollisionCandidate
    {
        public MeteoriteEntity Meteorite => meteorite;

        public double TimeOfImpact => hit.TimeOfImpact;

        public int TieBreakKind => 0;

        public Guid TargetId => trajectory.MissileId.Value;

        public void Apply(
            ITickPhaseContext context,
            MeteoriteCluster cluster,
            IMeteoriteImpactPolicy impactPolicy,
            HashSet<MissileId> interceptedMissiles,
            Dictionary<ShipId, SpaceShip> shipsById)
        {
            if (interceptedMissiles.Contains(trajectory.MissileId))
            {
                return;
            }

            DomainResult deactivation = context.DeactivateMissile(trajectory.MissileId, MissileDeactivationReason.HitTarget);
            _ = interceptedMissiles.Add(trajectory.MissileId);
            if (deactivation.IsFailure)
            {
                return;
            }

            MeteoriteMissileImpactOutcome outcome = impactPolicy.EvaluateMissileImpact(meteorite);
            context.RecordDomainEvent(new MeteoriteMissileCollisionEvent(
                Guid.NewGuid(),
                context.OccurredAtUtc,
                context.SessionId,
                context.TickNumber,
                meteorite.Id,
                trajectory.MissileId,
                trajectory.OwnerFleetId,
                hit.TimeOfImpact,
                hit.ContactPoint));

            if (outcome.DestroyMeteorite)
            {
                _ = cluster.DeactivateMeteorite(meteorite.Id, MeteoriteDeactivationReason.InterceptedMissile);
            }
        }
    }

    private sealed class ShipCollisionCandidate(
        MeteoriteEntity meteorite,
        ShipTickTrajectory trajectory,
        CollisionResult hit) : ICollisionCandidate
    {
        public MeteoriteEntity Meteorite => meteorite;

        public double TimeOfImpact => hit.TimeOfImpact;

        public int TieBreakKind => 1;

        public Guid TargetId => trajectory.ShipId.Value;

        public void Apply(
            ITickPhaseContext context,
            MeteoriteCluster cluster,
            IMeteoriteImpactPolicy impactPolicy,
            HashSet<MissileId> interceptedMissiles,
            Dictionary<ShipId, SpaceShip> shipsById)
        {
            if (!shipsById.TryGetValue(trajectory.ShipId, out SpaceShip? ship))
            {
                return;
            }

            MeteoriteShipImpactOutcome outcome = impactPolicy.EvaluateShipImpact(meteorite, ship);
            DomainResult queued = context.QueueShipDamage(ship.Id, outcome.RawDamage);
            if (queued.IsFailure)
            {
                return;
            }

            context.RecordDomainEvent(new MeteoriteShipCollisionEvent(
                Guid.NewGuid(),
                context.OccurredAtUtc,
                context.SessionId,
                context.TickNumber,
                meteorite.Id,
                ship.Id,
                trajectory.FleetId,
                hit.TimeOfImpact,
                hit.ContactPoint,
                meteorite.ImpactForce,
                outcome.IsFatal,
                outcome.RawDamage));

            if (outcome.DestroyMeteorite)
            {
                _ = cluster.DeactivateMeteorite(meteorite.Id, MeteoriteDeactivationReason.ImpactedShip);
            }
        }
    }
}
