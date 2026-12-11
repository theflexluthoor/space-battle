using SpaceBattle.BattleCore.Entities;
using SpaceBattle.BattleCore.Extensions;
using SpaceBattle.BattleCore.Physics;
using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.Rules.Meteorites;

/// <summary>
/// Tick phase hook driving meteorite boundary spawning, constant-velocity movement,
/// continuous collision detection (reusing <see cref="ICollisionDetector"/>), batched ship damage,
/// missile interception in unified chronological <c>TimeOfImpact</c> order, and out-of-bounds cleanup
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

        for (int i = 0; i < _currentTickTrajectories.Count; i++)
        {
            MeteoriteTickTrajectory trajectory = _currentTickTrajectories[i];
            if (!_cluster.TryGetActive(trajectory.MeteoriteId, out MeteoriteEntity? meteorite))
            {
                continue;
            }

            ResolveMeteoriteCollisions(context, meteorite, trajectory.Sweep, interceptedMissiles, shipsById);
        }

        _ = _cluster.DeactivateOutOfBounds(context.SectorBounds);
        DrainClusterEvents(context);
        _currentTickTrajectories.Clear();
    }

    private void ResolveMeteoriteCollisions(
        ITickPhaseContext context,
        MeteoriteEntity meteorite,
        SweptCircle meteoriteSweep,
        HashSet<MissileId> interceptedMissiles,
        Dictionary<ShipId, SpaceShip> shipsById)
    {
        List<ICollisionCandidate> candidates = [];

        IReadOnlyList<MissileTickTrajectory> missiles = context.MissileTrajectories;
        for (int m = 0; m < missiles.Count; m++)
        {
            MissileTickTrajectory missileTrajectory = missiles[m];
            if (interceptedMissiles.Contains(missileTrajectory.MissileId))
            {
                continue;
            }

            CollisionResult hit = context.CollisionDetector.Detect(meteoriteSweep, missileTrajectory.Sweep);
            if (hit.HasCollided)
            {
                candidates.Add(new MissileCollisionCandidate(missileTrajectory, hit));
            }
        }

        IReadOnlyList<ShipTickTrajectory> shipTrajectories = context.ShipTrajectories;
        for (int s = 0; s < shipTrajectories.Count; s++)
        {
            ShipTickTrajectory shipTrajectory = shipTrajectories[s];
            CollisionResult hit = context.CollisionDetector.Detect(meteoriteSweep, shipTrajectory.Sweep);
            if (hit.HasCollided)
            {
                candidates.Add(new ShipCollisionCandidate(shipTrajectory, hit));
            }
        }

        if (candidates.Count > 1)
        {
            candidates.Sort(CompareCandidates);
        }

        for (int c = 0; c < candidates.Count; c++)
        {
            bool meteoriteDestroyed = candidates[c].Apply(
                context,
                meteorite,
                _cluster,
                _impactPolicy,
                interceptedMissiles,
                shipsById);

            if (meteoriteDestroyed)
            {
                break;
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
        return kindComparison != 0
            ? kindComparison
            : left.TargetId.CompareTo(right.TargetId);
    }

    private interface ICollisionCandidate
    {
        double TimeOfImpact { get; }

        int TieBreakKind { get; }

        Guid TargetId { get; }

        bool Apply(
            ITickPhaseContext context,
            MeteoriteEntity meteorite,
            MeteoriteCluster cluster,
            IMeteoriteImpactPolicy impactPolicy,
            HashSet<MissileId> interceptedMissiles,
            Dictionary<ShipId, SpaceShip> shipsById);
    }

    private sealed class MissileCollisionCandidate(
        MissileTickTrajectory trajectory,
        CollisionResult hit) : ICollisionCandidate
    {
        public double TimeOfImpact => hit.TimeOfImpact;

        public int TieBreakKind => 0;

        public Guid TargetId => trajectory.MissileId.Value;

        public bool Apply(
            ITickPhaseContext context,
            MeteoriteEntity meteorite,
            MeteoriteCluster cluster,
            IMeteoriteImpactPolicy impactPolicy,
            HashSet<MissileId> interceptedMissiles,
            Dictionary<ShipId, SpaceShip> shipsById)
        {
            MeteoriteMissileImpactOutcome outcome = impactPolicy.EvaluateMissileImpact(meteorite);
            _ = context.DeactivateMissile(trajectory.MissileId, MissileDeactivationReason.HitTarget);
            _ = interceptedMissiles.Add(trajectory.MissileId);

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
                return true;
            }

            return false;
        }
    }

    private sealed class ShipCollisionCandidate(
        ShipTickTrajectory trajectory,
        CollisionResult hit) : ICollisionCandidate
    {
        public double TimeOfImpact => hit.TimeOfImpact;

        public int TieBreakKind => 1;

        public Guid TargetId => trajectory.ShipId.Value;

        public bool Apply(
            ITickPhaseContext context,
            MeteoriteEntity meteorite,
            MeteoriteCluster cluster,
            IMeteoriteImpactPolicy impactPolicy,
            HashSet<MissileId> interceptedMissiles,
            Dictionary<ShipId, SpaceShip> shipsById)
        {
            if (!shipsById.TryGetValue(trajectory.ShipId, out SpaceShip? ship))
            {
                return false;
            }

            MeteoriteShipImpactOutcome outcome = impactPolicy.EvaluateShipImpact(meteorite, ship);
            _ = context.QueueShipDamage(ship.Id, outcome.RawDamage);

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
                return true;
            }

            return false;
        }
    }
}
