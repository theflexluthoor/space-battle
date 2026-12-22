using System.Buffers.Binary;
using System.Collections.ObjectModel;

using SpaceBattle.BattleCore.Abstractions;
using SpaceBattle.BattleCore.Catalogs;
using SpaceBattle.BattleCore.Commands;
using SpaceBattle.BattleCore.Damage;
using SpaceBattle.BattleCore.Entities;
using SpaceBattle.BattleCore.Extensions;
using SpaceBattle.BattleCore.Physics;
using SpaceBattle.BattleCore.Policies;
using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.BattleCore.Randomness;
using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Session;

/// <summary>
/// Aggregate root orchestrating a deterministic battle simulation across six canonical tick phases
/// (Flows 3.1, 3.6, 3.10-3.12; resolves Hot Spots HS-6 and HS-7).
/// Single-threaded by design (Thread Confinement); extension rules attach via <see cref="IRuleExecutionPipeline"/> (DIP/OCP).
/// </summary>
public sealed class BattleSession
{
    private readonly FleetAggregate[] _fleets;
    private readonly ReadOnlyCollection<FleetAggregate> _fleetsView;
    private readonly Dictionary<FleetId, IBotCommandSource> _botSourcesByFleet;
    private readonly Dictionary<FleetId, FleetVisibilitySnapshot> _visibilityByFleet;
    private readonly Dictionary<ShipId, SpaceShip> _shipsById;
    private readonly List<MissileEntity> _activeMissiles = [];
    private readonly Dictionary<MissileId, MissileEntity> _activeMissilesById = [];
    private readonly Dictionary<(ShipId ShipId, WeaponTypeId WeaponTypeId), long> _weaponNextReadyTick = [];
    private readonly List<IDomainEvent> _domainEvents = [];

    private readonly WeaponCatalog? _weaponCatalog;
    private readonly TimeProvider _timeProvider;
    private readonly ICollisionDetector _collisionDetector;
    private readonly IDamageModel _damageModel;
    private readonly IVictoryConditionsPolicy _victoryPolicy;
    private readonly ISensorVisibilityPolicy _sensorPolicy;
    private readonly IRuleExecutionPipeline _rulePipeline;
    private readonly IRandomSource _randomSource;

    private ulong _missileSequence;

    private BattleSession(
        BattleSessionConfig config,
        FleetAggregate[] fleets,
        Dictionary<FleetId, IBotCommandSource> botSourcesByFleet,
        WeaponCatalog weaponCatalog,
        TimeProvider timeProvider,
        ICollisionDetector collisionDetector,
        IDamageModel damageModel,
        IVictoryConditionsPolicy victoryPolicy,
        ISensorVisibilityPolicy sensorPolicy,
        IRuleExecutionPipeline rulePipeline,
        IRandomSource randomSource)
    {
        Config = config;
        _fleets = fleets;
        _fleetsView = Array.AsReadOnly(fleets);
        _botSourcesByFleet = botSourcesByFleet;
        _visibilityByFleet = new Dictionary<FleetId, FleetVisibilitySnapshot>(fleets.Length);
        _shipsById = [];

        foreach (FleetAggregate fleet in fleets)
        {
            foreach (SpaceShip ship in fleet.Ships)
            {
                _shipsById.Add(ship.Id, ship);
            }
        }

        _weaponCatalog = weaponCatalog;
        _timeProvider = timeProvider;
        _collisionDetector = collisionDetector;
        _damageModel = damageModel;
        _victoryPolicy = victoryPolicy;
        _sensorPolicy = sensorPolicy;
        _rulePipeline = rulePipeline;
        _randomSource = randomSource;

        Status = BattleSessionStatus.Running;
        Outcome = BattleOutcomeEvaluation.InProgress();

        DomainResult initialSensors = RefreshSensorVisibility(tickNumber: 0);
        if (initialSensors.IsFailure)
        {
            throw new InvalidOperationException(
                $"Initial sensor visibility failed: {initialSensors.Error.Code} – {initialSensors.Error.Message}");
        }

        _domainEvents.Add(new BattleSessionInitializedEvent(
            Guid.NewGuid(),
            _timeProvider.GetUtcNow(),
            config.SessionId,
            config.SeasonId,
            fleets[0].Id,
            fleets[0].PlayerId,
            fleets[1].Id,
            fleets[1].PlayerId,
            config.MaxTicks,
            config.Seed,
            config.IsRated));
    }

    private BattleSession(
        BattleSessionConfig config,
        DomainError cancellationReason,
        TimeProvider timeProvider)
    {
        Config = config;
        _fleets = [];
        _fleetsView = ReadOnlyCollection<FleetAggregate>.Empty;
        _botSourcesByFleet = [];
        _visibilityByFleet = [];
        _shipsById = [];
        _timeProvider = timeProvider;
        _collisionDetector = new ContinuousCollisionDetector();
        _damageModel = new ShieldFirstDamageModel(timeProvider);
        _victoryPolicy = new StandardVictoryConditionsPolicy();
        _sensorPolicy = CreateDefaultSensorPolicy(config.SectorBounds, timeProvider);
        _rulePipeline = new NoOpRuleExecutionPipeline();
        _randomSource = new SeededRandomSource(config.Seed);

        Status = BattleSessionStatus.Cancelled;
        Outcome = BattleOutcomeEvaluation.InProgress();
        CancellationReason = cancellationReason;

        _domainEvents.Add(new BattleSessionCancelledEvent(
            Guid.NewGuid(),
            _timeProvider.GetUtcNow(),
            config.SessionId,
            cancellationReason.Code,
            cancellationReason.Message));
    }

    public SessionId Id => Config.SessionId;

    public BattleSessionConfig Config { get; }

    public BattleSessionStatus Status { get; private set; }

    public int CurrentTick { get; private set; }

    public BattleOutcomeEvaluation Outcome { get; private set; }

    public DomainError? CancellationReason { get; }

    public BattleSessionCompletedEvent? CompletedEvent { get; private set; }

    public IReadOnlyList<FleetAggregate> Fleets => _fleetsView;

    public IReadOnlyList<MissileEntity> ActiveMissiles => Array.AsReadOnly(_activeMissiles.ToArray());

    public IReadOnlyList<IDomainEvent> DomainEvents => Array.AsReadOnly(_domainEvents.ToArray());

    public static BattleSession Create(
        BattleSessionConfig config,
        BattleFleetParticipant firstParticipant,
        BattleFleetParticipant secondParticipant,
        WeaponCatalog weaponCatalog,
        TimeProvider timeProvider,
        BattleSessionPolicies? policies = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(firstParticipant);
        ArgumentNullException.ThrowIfNull(secondParticipant);
        ArgumentNullException.ThrowIfNull(weaponCatalog);
        ArgumentNullException.ThrowIfNull(timeProvider);

        if (firstParticipant.Composition.SectorBounds != config.SectorBounds
            || secondParticipant.Composition.SectorBounds != config.SectorBounds)
        {
            return CreateCancelled(
                config,
                new DomainError(
                    "BattleSession.SectorBoundsMismatch",
                    "Fleet compositions must match the battle session sector bounds."),
                timeProvider);
        }

        DomainResult readiness = FleetComposition.ValidateArenaReadiness(
            firstParticipant.Composition,
            secondParticipant.Composition);
        if (readiness.IsFailure)
        {
            return CreateCancelled(config, readiness.Error, timeProvider);
        }

        BattleFleetParticipant first = firstParticipant;
        BattleFleetParticipant second = secondParticipant;
        if (second.Composition.FleetId < first.Composition.FleetId)
        {
            (first, second) = (second, first);
        }

        FleetAggregate firstFleet = first.Composition.CreateFleet(timeProvider);
        FleetAggregate secondFleet = second.Composition.CreateFleet(timeProvider);

        FleetAggregate[] fleets = [firstFleet, secondFleet];
        Dictionary<FleetId, IBotCommandSource> botSources = new()
        {
            [firstFleet.Id] = first.CommandSource,
            [secondFleet.Id] = second.CommandSource,
        };

        ICollisionDetector collisionDetector = policies?.CollisionDetector ?? new ContinuousCollisionDetector();
        IDamageModel damageModel = policies?.DamageModel ?? new ShieldFirstDamageModel(timeProvider);
        IVictoryConditionsPolicy victoryPolicy = policies?.VictoryPolicy ?? new StandardVictoryConditionsPolicy();
        ISensorVisibilityPolicy sensorPolicy = policies?.SensorPolicy
            ?? CreateDefaultSensorPolicy(config.SectorBounds, timeProvider);
        IRuleExecutionPipeline rulePipeline = policies?.RulePipeline ?? new NoOpRuleExecutionPipeline();
        IRandomSource randomSource = policies?.RandomSource ?? new SeededRandomSource(config.Seed);

        return new BattleSession(
            config,
            fleets,
            botSources,
            weaponCatalog,
            timeProvider,
            collisionDetector,
            damageModel,
            victoryPolicy,
            sensorPolicy,
            rulePipeline,
            randomSource);
    }

    public static BattleSession CreateCancelled(
        BattleSessionConfig config,
        DomainError cancellationReason,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(cancellationReason);
        ArgumentNullException.ThrowIfNull(timeProvider);

        return new BattleSession(config, cancellationReason, timeProvider);
    }

    public DomainResult<TickExecutionReport> StepTick()
    {
        if (Status != BattleSessionStatus.Running)
        {
            return DomainResult.Failure<TickExecutionReport>(
                "BattleSession.NotRunning",
                $"Cannot step tick when session '{Id}' has status '{Status}'.");
        }

        CurrentTick++;
        DateTimeOffset tickTimestamp = _timeProvider.GetUtcNow();

        // Phase 1: Refresh sensors before TickStart hooks so a sensor failure leaves zero side effects.
        if (_sensorPolicy.ShouldRecalculate(CurrentTick))
        {
            DomainResult sensorResult = RefreshSensorVisibility(CurrentTick);
            if (sensorResult.IsFailure)
            {
                CurrentTick--;
                return DomainResult.Failure<TickExecutionReport>(sensorResult.Error);
            }
        }

        List<IDomainEvent> tickEvents = [];
        Dictionary<ShipId, int> pendingDamageByShip = [];

        tickEvents.Add(new BattleTickIncrementedEvent(
            Guid.NewGuid(),
            tickTimestamp,
            Config.SessionId,
            CurrentTick));

        _rulePipeline.OnTickPhase(new TickPhaseContext(
            this,
            TickPhase.TickStart,
            tickTimestamp,
            tickEvents,
            ReadOnlyCollection<ShipTickTrajectory>.Empty,
            ReadOnlyCollection<MissileTickTrajectory>.Empty,
            pendingDamageByShip));

        Dictionary<ShipId, Vector2D> shipStartPositions = CaptureAliveShipStartPositions();

        // Phase 2: Query bots in canonical FleetId order before any Phase 3 state mutations (HS-6).
        (FleetAggregate Fleet, IBattleCommand[] Commands)[] fleetCommands = CollectCanonicalBotCommands(tickTimestamp, tickEvents);

        // Phase 3: Execute ship commands polymorphically via IRuleExecutionPipeline.
        ExecuteFleetCommands(fleetCommands, tickTimestamp, tickEvents);

        // Phase 4: Advance active missiles and invoke EnvironmentMovement hooks.
        Dictionary<MissileId, Vector2D> missileStartPositions = AdvanceActiveMissiles(tickEvents);

        ReadOnlyCollection<ShipTickTrajectory> shipTrajectories = Array.AsReadOnly(BuildAliveShipTrajectories(shipStartPositions));
        ReadOnlyCollection<MissileTickTrajectory> missileTrajectories = Array.AsReadOnly(BuildActiveMissileTrajectories(missileStartPositions));

        _rulePipeline.OnTickPhase(new TickPhaseContext(
            this,
            TickPhase.EnvironmentMovement,
            tickTimestamp,
            tickEvents,
            shipTrajectories,
            missileTrajectories,
            pendingDamageByShip));

        // Phase 5: Unified global chronological CCD across BattleCore missiles/ships and plugin hazards (HS-6, HS-7).
        List<ScheduledMissileShipHit> scheduledHits = DetectMissileShipCollisions(
            shipStartPositions,
            missileStartPositions,
            out Dictionary<MissileId, double> scheduledMissileImpactTimes);

        _rulePipeline.OnTickPhase(new TickPhaseContext(
            this,
            TickPhase.CollisionResolution,
            tickTimestamp,
            tickEvents,
            shipTrajectories,
            missileTrajectories,
            pendingDamageByShip,
            scheduledMissileImpactTimes));

        CommitSurvivingMissileShipHits(
            scheduledHits,
            tickTimestamp,
            tickEvents,
            pendingDamageByShip);

        DeactivateOutOfBoundsMissiles(tickEvents);
        PruneInactiveMissiles();
        DomainResult damageResult = ApplyBatchedShipDamage(pendingDamageByShip, tickEvents);
        if (damageResult.IsFailure)
        {
            return DomainResult.Failure<TickExecutionReport>(damageResult.Error);
        }

        // Phase 6: Fleet status, victory evaluation, completion event generation, and TickEnd hooks.
        DomainResult outcomeResult = EvaluateFleetStatusesAndOutcome(tickTimestamp, tickEvents);
        if (outcomeResult.IsFailure)
        {
            return DomainResult.Failure<TickExecutionReport>(outcomeResult.Error);
        }

        _rulePipeline.OnTickPhase(new TickPhaseContext(
            this,
            TickPhase.TickEnd,
            tickTimestamp,
            tickEvents,
            ReadOnlyCollection<ShipTickTrajectory>.Empty,
            ReadOnlyCollection<MissileTickTrajectory>.Empty,
            pendingDamageByShip));

        _domainEvents.AddRange(tickEvents);

        SectorRadarSnapshot radarSnapshot = CaptureRadarSnapshot();
        TickExecutionReport report = new(
            Config.SessionId,
            CurrentTick,
            Status,
            Outcome,
            radarSnapshot,
            tickEvents,
            CompletedEvent);

        return DomainResult.Success(report);
    }

    public DomainResult<IReadOnlyList<TickExecutionReport>> RunToCompletion()
    {
        if (Status != BattleSessionStatus.Running)
        {
            return DomainResult.Failure<IReadOnlyList<TickExecutionReport>>(
                "BattleSession.NotRunning",
                $"Cannot run session '{Id}' to completion when status is '{Status}'.");
        }

        List<TickExecutionReport> reports = [];
        while (Status == BattleSessionStatus.Running)
        {
            reports.Add(StepTick().Value);
        }

        return DomainResult.Success<IReadOnlyList<TickExecutionReport>>(Array.AsReadOnly(reports.ToArray()));
    }

    public SectorRadarSnapshot CaptureRadarSnapshot()
    {
        FleetTelemetrySnapshot[] fleetSnapshots = new FleetTelemetrySnapshot[_fleets.Length];
        for (int i = 0; i < _fleets.Length; i++)
        {
            FleetAggregate fleet = _fleets[i];
            ShipTelemetry[] ships = new ShipTelemetry[fleet.Ships.Count];
            for (int s = 0; s < fleet.Ships.Count; s++)
            {
                ships[s] = fleet.Ships[s].ToTelemetry();
            }

            fleetSnapshots[i] = new FleetTelemetrySnapshot(
                fleet.Id,
                fleet.PlayerId,
                fleet.AliveShipCount,
                fleet.Ships.Count,
                fleet.IsDestroyed,
                ships,
                _visibilityByFleet[fleet.Id]);
        }

        MissileTelemetry[] missileSnapshots = _activeMissiles
            .OrderBy(static missile => missile.Id)
            .Select(static missile => missile.ToTelemetry())
            .ToArray();

        return new SectorRadarSnapshot(
            Config.SessionId,
            CurrentTick,
            Status,
            Config.SectorBounds,
            fleetSnapshots,
            missileSnapshots,
            Outcome);
    }

    public async Task<DomainResult> PublishCompletionAsync(
        IIntegrationEventPublisher publisher,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(publisher);

        if (CompletedEvent is null)
        {
            return DomainResult.Failure(
                "BattleSession.NotCompleted",
                $"Battle session '{Id}' has not completed yet.");
        }

        await publisher.PublishAsync(CompletedEvent, cancellationToken).ConfigureAwait(false);
        return DomainResult.Success();
    }

    public void ClearDomainEvents()
    {
        _domainEvents.Clear();
    }

    private static PeriodicSensorPolicy CreateDefaultSensorPolicy(SectorBounds bounds, TimeProvider timeProvider)
    {
        double visionRadius = Math.Min(double.Hypot(bounds.Width, bounds.Height), double.MaxValue);
        SensorProfile profile = SensorProfile.Create(visionRadius, refreshIntervalTicks: 1).Value;
        return PeriodicSensorPolicy.Create(profile, timeProvider).Value;
    }

    private static void AddPendingDamage(Dictionary<ShipId, int> pendingDamageByShip, ShipId shipId, int rawDamage)
    {
        if (pendingDamageByShip.TryGetValue(shipId, out int existing))
        {
            pendingDamageByShip[shipId] = (int)Math.Min((long)existing + rawDamage, int.MaxValue);
        }
        else
        {
            pendingDamageByShip[shipId] = rawDamage;
        }
    }

    private static void DrainEvents(
        IReadOnlyList<IDomainEvent> sourceEvents,
        Action clearSource,
        List<IDomainEvent> destination)
    {
        for (int i = 0; i < sourceEvents.Count; i++)
        {
            destination.Add(sourceEvents[i]);
        }

        clearSource();
    }

    private DomainResult RefreshSensorVisibility(int tickNumber)
    {
        FleetVisibilitySnapshot[] computedSnapshots = new FleetVisibilitySnapshot[_fleets.Length];
        for (int i = 0; i < _fleets.Length; i++)
        {
            DomainResult<FleetVisibilitySnapshot> computed = _sensorPolicy
                .ComputeVisibility(_fleets[i], _fleets, _activeMissiles, tickNumber);
            if (computed.IsFailure)
            {
                return DomainResult.Failure(computed.Error);
            }

            computedSnapshots[i] = computed.Value;
        }

        for (int i = 0; i < _fleets.Length; i++)
        {
            _visibilityByFleet[_fleets[i].Id] = computedSnapshots[i];
        }

        return DomainResult.Success();
    }

    private Dictionary<ShipId, Vector2D> CaptureAliveShipStartPositions()
    {
        Dictionary<ShipId, Vector2D> positions = [];
        for (int f = 0; f < _fleets.Length; f++)
        {
            FleetAggregate fleet = _fleets[f];
            for (int s = 0; s < fleet.Ships.Count; s++)
            {
                SpaceShip ship = fleet.Ships[s];
                if (ship.IsAlive)
                {
                    positions[ship.Id] = ship.Position;
                }
            }
        }

        return positions;
    }

    private (FleetAggregate Fleet, IBattleCommand[] Commands)[] CollectCanonicalBotCommands(
        DateTimeOffset tickTimestamp,
        List<IDomainEvent> tickEvents)
    {
        (FleetAggregate Fleet, IBattleCommand[] Commands)[] collected =
            new (FleetAggregate, IBattleCommand[])[_fleets.Length];

        for (int i = 0; i < _fleets.Length; i++)
        {
            FleetAggregate fleet = _fleets[i];
            ShipTelemetry[] friendlyTelemetry = new ShipTelemetry[fleet.Ships.Count];
            for (int s = 0; s < fleet.Ships.Count; s++)
            {
                friendlyTelemetry[s] = fleet.Ships[s].ToTelemetry();
            }

            FleetVisibilitySnapshot visibility = _visibilityByFleet[fleet.Id];
            BotDecisionContext decisionContext = new(
                fleet.Id,
                CurrentTick,
                Config.SectorBounds,
                friendlyTelemetry,
                visibility.VisibleEnemyShips,
                visibility.VisibleMissiles);

            IReadOnlyList<IBattleCommand>? rawCommands;
            try
            {
                rawCommands = _botSourcesByFleet[fleet.Id].GetCommands(decisionContext);
            }
            catch (Exception ex)
            {
                rawCommands = null;
                tickEvents.Add(new BattleCommandRejectedEvent(
                    Guid.NewGuid(),
                    tickTimestamp,
                    Config.SessionId,
                    CurrentTick,
                    fleet.Id,
                    fleet.Ships[0].Id,
                    "BotDecision",
                    "BattleSession.BotException",
                    $"Bot for fleet '{fleet.Id}' threw {ex.GetType().Name}: {ex.Message}"));
            }

            IBattleCommand[] orderedCommands = rawCommands is null
                ? []
                : rawCommands
                    .Where(static command => command is not null)
                    .OrderBy(static command => command.ShipId)
                    .ToArray();

            collected[i] = (fleet, orderedCommands);
        }

        return collected;
    }

    private void ExecuteFleetCommands(
        (FleetAggregate Fleet, IBattleCommand[] Commands)[] fleetCommands,
        DateTimeOffset tickTimestamp,
        List<IDomainEvent> tickEvents)
    {
        for (int i = 0; i < fleetCommands.Length; i++)
        {
            FleetAggregate fleet = fleetCommands[i].Fleet;
            IBattleCommand[] commands = fleetCommands[i].Commands;
            SessionBattleCommandContext commandContext = new(this, fleet, tickTimestamp, tickEvents);

            for (int c = 0; c < commands.Length; c++)
            {
                IBattleCommand command = commands[c];
                if (!fleet.TryGetShip(command.ShipId, out _))
                {
                    tickEvents.Add(new BattleCommandRejectedEvent(
                        Guid.NewGuid(),
                        tickTimestamp,
                        Config.SessionId,
                        CurrentTick,
                        fleet.Id,
                        command.ShipId,
                        command.CommandType,
                        "BattleSession.UnauthorizedShipCommand",
                        $"Ship '{command.ShipId}' does not belong to fleet '{fleet.Id}'."));
                    continue;
                }

                try
                {
                    _ = command.Execute(commandContext);
                }
                catch (Exception ex)
                {
                    tickEvents.Add(new BattleCommandRejectedEvent(
                        Guid.NewGuid(),
                        tickTimestamp,
                        Config.SessionId,
                        CurrentTick,
                        fleet.Id,
                        command.ShipId,
                        command.CommandType,
                        "BattleSession.CommandException",
                        $"Command '{command.CommandType}' threw {ex.GetType().Name}: {ex.Message}"));
                }
            }
        }
    }

    private Dictionary<MissileId, Vector2D> AdvanceActiveMissiles(List<IDomainEvent> tickEvents)
    {
        _activeMissiles.Sort(static (left, right) => left.Id.CompareTo(right.Id));
        Dictionary<MissileId, Vector2D> startPositions = new(_activeMissiles.Count);

        for (int i = 0; i < _activeMissiles.Count; i++)
        {
            MissileEntity missile = _activeMissiles[i];
            startPositions[missile.Id] = missile.Position;
            _ = missile.Advance();
            DrainEvents(missile.DomainEvents, missile.ClearDomainEvents, tickEvents);
        }

        return startPositions;
    }

    private ShipTickTrajectory[] BuildAliveShipTrajectories(Dictionary<ShipId, Vector2D> shipStartPositions)
    {
        List<ShipTickTrajectory> trajectories = [];
        for (int f = 0; f < _fleets.Length; f++)
        {
            FleetAggregate fleet = _fleets[f];
            for (int s = 0; s < fleet.Ships.Count; s++)
            {
                SpaceShip ship = fleet.Ships[s];
                if (!ship.IsAlive)
                {
                    continue;
                }

                SweptCircle sweep = SweptCircle.Create(
                    shipStartPositions[ship.Id],
                    ship.Position,
                    ship.ShipClass.HitboxRadius).Value;

                trajectories.Add(new ShipTickTrajectory(ship.Id, fleet.Id, sweep));
            }
        }

        return [.. trajectories];
    }

    private MissileTickTrajectory[] BuildActiveMissileTrajectories(Dictionary<MissileId, Vector2D> missileStartPositions)
    {
        List<MissileTickTrajectory> trajectories = [];
        for (int i = 0; i < _activeMissiles.Count; i++)
        {
            MissileEntity missile = _activeMissiles[i];
            if (!missile.IsActive)
            {
                continue;
            }

            SweptCircle sweep = SweptCircle.Create(
                missileStartPositions[missile.Id],
                missile.Position,
                missile.WeaponType.BlastRadius).Value;

            trajectories.Add(new MissileTickTrajectory(missile.Id, missile.OwnerFleetId, sweep));
        }

        return [.. trajectories];
    }

    private List<ScheduledMissileShipHit> DetectMissileShipCollisions(
        Dictionary<ShipId, Vector2D> shipStartPositions,
        Dictionary<MissileId, Vector2D> missileStartPositions,
        out Dictionary<MissileId, double> scheduledMissileImpactTimes)
    {
        List<ScheduledMissileShipHit> scheduledHits = [];
        scheduledMissileImpactTimes = [];

        for (int m = 0; m < _activeMissiles.Count; m++)
        {
            MissileEntity missile = _activeMissiles[m];
            SweptCircle missileSweep = SweptCircle.Create(
                missileStartPositions[missile.Id],
                missile.Position,
                missile.WeaponType.BlastRadius).Value;

            SpaceShip? bestTarget = null;
            CollisionResult bestHit = CollisionResult.None;

            for (int f = 0; f < _fleets.Length; f++)
            {
                FleetAggregate fleet = _fleets[f];
                if (fleet.Id == missile.OwnerFleetId)
                {
                    continue;
                }

                for (int s = 0; s < fleet.Ships.Count; s++)
                {
                    SpaceShip ship = fleet.Ships[s];
                    if (!ship.IsAlive)
                    {
                        continue;
                    }

                    SweptCircle shipSweep = SweptCircle.Create(
                        shipStartPositions[ship.Id],
                        ship.Position,
                        ship.ShipClass.HitboxRadius).Value;

                    CollisionResult hit = _collisionDetector.Detect(missileSweep, shipSweep);
                    if (!hit.HasCollided)
                    {
                        continue;
                    }

                    if (bestTarget is null || hit.TimeOfImpact < bestHit.TimeOfImpact)
                    {
                        bestTarget = ship;
                        bestHit = hit;
                    }
                }
            }

            if (bestTarget is not null)
            {
                scheduledHits.Add(new ScheduledMissileShipHit(missile, bestTarget, bestHit));
                scheduledMissileImpactTimes[missile.Id] = bestHit.TimeOfImpact;
            }
        }

        return scheduledHits;
    }

    private void CommitSurvivingMissileShipHits(
        List<ScheduledMissileShipHit> scheduledHits,
        DateTimeOffset tickTimestamp,
        List<IDomainEvent> tickEvents,
        Dictionary<ShipId, int> pendingDamageByShip)
    {
        if (scheduledHits.Count > 1)
        {
            scheduledHits.Sort(static (left, right) =>
            {
                int timeCmp = left.Hit.TimeOfImpact.CompareTo(right.Hit.TimeOfImpact);
                return timeCmp != 0 ? timeCmp : left.Missile.Id.CompareTo(right.Missile.Id);
            });
        }

        for (int i = 0; i < scheduledHits.Count; i++)
        {
            ScheduledMissileShipHit scheduled = scheduledHits[i];
            if (!scheduled.Missile.IsActive)
            {
                continue;
            }

            _ = scheduled.Missile.Deactivate(MissileDeactivationReason.HitTarget);
            DrainEvents(scheduled.Missile.DomainEvents, scheduled.Missile.ClearDomainEvents, tickEvents);

            tickEvents.Add(new CollisionDetectedEvent(
                Guid.NewGuid(),
                tickTimestamp,
                CurrentTick,
                scheduled.Hit.TimeOfImpact,
                scheduled.Hit.ContactPoint));

            tickEvents.Add(new DirectHitRecordedEvent(
                Guid.NewGuid(),
                tickTimestamp,
                CurrentTick,
                scheduled.Missile.Id,
                scheduled.TargetShip.Id,
                scheduled.TargetShip.FleetId,
                scheduled.Hit.TimeOfImpact,
                scheduled.Hit.ContactPoint,
                scheduled.Missile.WeaponType.Damage));

            AddPendingDamage(pendingDamageByShip, scheduled.TargetShip.Id, scheduled.Missile.WeaponType.Damage);
        }
    }

    private readonly record struct ScheduledMissileShipHit(
        MissileEntity Missile,
        SpaceShip TargetShip,
        CollisionResult Hit);

    private void DeactivateOutOfBoundsMissiles(List<IDomainEvent> tickEvents)
    {
        for (int i = 0; i < _activeMissiles.Count; i++)
        {
            MissileEntity missile = _activeMissiles[i];
            if (!missile.IsActive || Config.SectorBounds.Contains(missile.Position))
            {
                continue;
            }

            _ = missile.Deactivate(MissileDeactivationReason.OutOfBounds);
            DrainEvents(missile.DomainEvents, missile.ClearDomainEvents, tickEvents);
        }
    }

    private void PruneInactiveMissiles()
    {
        for (int i = _activeMissiles.Count - 1; i >= 0; i--)
        {
            MissileEntity missile = _activeMissiles[i];
            if (!missile.IsActive)
            {
                _activeMissiles.RemoveAt(i);
                _ = _activeMissilesById.Remove(missile.Id);
            }
        }
    }

    private DomainResult ApplyBatchedShipDamage(
        Dictionary<ShipId, int> pendingDamageByShip,
        List<IDomainEvent> tickEvents)
    {
        List<(FleetAggregate Fleet, SpaceShip Ship, DamageBreakdown Breakdown)> calculated = [];
        for (int f = 0; f < _fleets.Length; f++)
        {
            FleetAggregate fleet = _fleets[f];
            for (int s = 0; s < fleet.Ships.Count; s++)
            {
                SpaceShip ship = fleet.Ships[s];
                if (!pendingDamageByShip.TryGetValue(ship.Id, out int totalRawDamage))
                {
                    continue;
                }

                DomainResult<DamageBreakdown> breakdownResult = _damageModel.CalculateDamage(totalRawDamage, ship.Shield);
                if (breakdownResult.IsFailure)
                {
                    return DomainResult.Failure(breakdownResult.Error);
                }

                calculated.Add((fleet, ship, breakdownResult.Value));
            }
        }

        for (int i = 0; i < calculated.Count; i++)
        {
            (FleetAggregate fleet, SpaceShip ship, DamageBreakdown breakdown) = calculated[i];
            _ = fleet.ApplyDamageToShip(ship.Id, breakdown.ShieldDamage, breakdown.HullDamage);
            DrainEvents(ship.DomainEvents, ship.ClearDomainEvents, tickEvents);
        }

        return DomainResult.Success();
    }

    private DomainResult EvaluateFleetStatusesAndOutcome(DateTimeOffset tickTimestamp, List<IDomainEvent> tickEvents)
    {
        for (int i = 0; i < _fleets.Length; i++)
        {
            FleetAggregate fleet = _fleets[i];
            DrainEvents(fleet.DomainEvents, fleet.ClearDomainEvents, tickEvents);
        }

        DomainResult<BattleOutcomeEvaluation> evalResult = _victoryPolicy.Evaluate(_fleets, CurrentTick, Config.MaxTicks);
        if (evalResult.IsFailure)
        {
            return DomainResult.Failure(evalResult.Error);
        }

        BattleOutcomeEvaluation evaluation = evalResult.Value;
        BattleSessionCompletedEvent? completedEvent = null;

        if (evaluation.IsFinished)
        {
            if (evaluation.Status == VictoryEvaluationStatus.Victory)
            {
                PlayerId winnerId = evaluation.WinnerPlayerId!.Value;
                FleetId winnerFleetId = evaluation.WinnerFleetId!.Value;
                bool matchesParticipant =
                    (winnerFleetId == _fleets[0].Id && winnerId == _fleets[0].PlayerId)
                    || (winnerFleetId == _fleets[1].Id && winnerId == _fleets[1].PlayerId);
                if (!matchesParticipant)
                {
                    return DomainResult.Failure(
                        "BattleSession.InvalidWinnerPlayer",
                        $"Victory policy returned fleet '{winnerFleetId}' / player '{winnerId}' that do not match session '{Config.SessionId}'.");
                }

                completedEvent = BattleSessionCompletedEvent.CreateVictory(
                    Config.SessionId,
                    Config.SeasonId,
                    _fleets[0].PlayerId,
                    _fleets[1].PlayerId,
                    winnerId,
                    Config.IsRated,
                    CurrentTick,
                    tickTimestamp);
            }
            else
            {
                completedEvent = BattleSessionCompletedEvent.CreateDraw(
                    Config.SessionId,
                    Config.SeasonId,
                    _fleets[0].PlayerId,
                    _fleets[1].PlayerId,
                    Config.IsRated,
                    CurrentTick,
                    tickTimestamp);
            }
        }

        Outcome = evaluation;

        tickEvents.Add(new BattleOutcomeEvaluatedEvent(
            Guid.NewGuid(),
            tickTimestamp,
            CurrentTick,
            evaluation));

        if (!evaluation.IsFinished)
        {
            return DomainResult.Success();
        }

        CompletedEvent = completedEvent;
        Status = BattleSessionStatus.Completed;

        tickEvents.Add(new BattleSessionFinishedEvent(
            Guid.NewGuid(),
            tickTimestamp,
            Config.SessionId,
            CurrentTick,
            evaluation));

        return DomainResult.Success();
    }

    private MissileId NextDeterministicMissileId()
    {
        _missileSequence++;
        Span<byte> bytes = stackalloc byte[16];
        BinaryPrimitives.WriteInt32LittleEndian(bytes[..4], Config.Seed);
        BinaryPrimitives.WriteInt32LittleEndian(bytes[4..8], CurrentTick);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes[8..16], _missileSequence);
        return MissileId.From(new Guid(bytes));
    }

    private void RegisterMissile(MissileEntity missile)
    {
        _activeMissiles.Add(missile);
        _activeMissilesById.Add(missile.Id, missile);
    }

    private sealed class SessionBattleCommandContext : IBattleCommandContext
    {
        private readonly BattleSession _session;
        private readonly FleetAggregate _fleet;
        private readonly DateTimeOffset _tickTimestamp;
        private readonly List<IDomainEvent> _tickEvents;
        private readonly HashSet<ShipId> _movedShipsThisTick = [];
        private readonly HashSet<ShipId> _rotatedShipsThisTick = [];

        public SessionBattleCommandContext(
            BattleSession session,
            FleetAggregate fleet,
            DateTimeOffset tickTimestamp,
            List<IDomainEvent> tickEvents)
        {
            _session = session;
            _fleet = fleet;
            _tickTimestamp = tickTimestamp;
            _tickEvents = tickEvents;
        }

        public DomainResult MoveShip(ShipId shipId)
        {
            DomainResult<SpaceShip> shipResult = TryGetOperationalShip(shipId, MoveShipCommand.CanonicalType);
            if (shipResult.IsFailure)
            {
                return DomainResult.Failure(shipResult.Error);
            }

            if (_movedShipsThisTick.Contains(shipId))
            {
                DomainError alreadyMovedError = new(
                    "BattleSession.AlreadyMovedThisTick",
                    $"Ship '{shipId}' has already moved on tick {_session.CurrentTick}.");
                RecordRejected(shipId, MoveShipCommand.CanonicalType, alreadyMovedError);
                return DomainResult.Failure(alreadyMovedError);
            }

            SpaceShip ship = shipResult.Value;
            Vector2D nextPosition = ship.Position.Add(ship.Velocity);
            if (!_session.Config.SectorBounds.ContainsCircle(nextPosition, ship.ShipClass.HitboxRadius))
            {
                DomainError boundsError = new DomainError(
                    "BattleSession.ShipOutOfBounds",
                    $"Ship '{shipId}' cannot move outside the sector bounds.");
                RecordRejected(shipId, MoveShipCommand.CanonicalType, boundsError);
                return DomainResult.Failure(boundsError);
            }

            foreach (SpaceShip other in _session._shipsById.Values)
            {
                if (other.Id == ship.Id || !other.IsAlive)
                {
                    continue;
                }

                double minClearance = ship.ShipClass.HitboxRadius + other.ShipClass.HitboxRadius;
                if (nextPosition.DistanceTo(other.Position) < minClearance)
                {
                    DomainError collisionError = new(
                        "BattleSession.ShipCollisionBlocked",
                        $"Ship '{shipId}' cannot move into occupied space of ship '{other.Id}'.");
                    RecordRejected(shipId, MoveShipCommand.CanonicalType, collisionError);
                    return DomainResult.Failure(collisionError);
                }
            }

            BattleActionContext actionContext = CreateActionContext(ship, MoveShipCommand.CanonicalType);
            ActionInterceptionDecision decision = _session._rulePipeline.BeforeAction(actionContext);
            if (decision.IsBlocked)
            {
                RecordBlocked(shipId, MoveShipCommand.CanonicalType, decision);
                return DomainResult.Failure(decision.Reason!);
            }

            _ = ship.MoveStraight();
            _ = _movedShipsThisTick.Add(shipId);
            DrainEvents(ship.DomainEvents, ship.ClearDomainEvents, _tickEvents);
            NotifyActionCommitted(shipId, MoveShipCommand.CanonicalType, actionContext);
            return DomainResult.Success();
        }

        public DomainResult RotateShip(ShipId shipId, RotationDirection direction, int steps)
        {
            DomainResult<SpaceShip> shipResult = TryGetOperationalShip(shipId, RotateShipCommand.CanonicalType);
            if (shipResult.IsFailure)
            {
                return DomainResult.Failure(shipResult.Error);
            }

            if (_rotatedShipsThisTick.Contains(shipId))
            {
                DomainError alreadyRotatedError = new(
                    "BattleSession.AlreadyRotatedThisTick",
                    $"Ship '{shipId}' has already rotated on tick {_session.CurrentTick}.");
                RecordRejected(shipId, RotateShipCommand.CanonicalType, alreadyRotatedError);
                return DomainResult.Failure(alreadyRotatedError);
            }

            SpaceShip ship = shipResult.Value;
            DomainResult<DiscreteAngle> preview = ship.Heading.Rotate(direction, steps);
            if (preview.IsFailure)
            {
                RecordRejected(shipId, RotateShipCommand.CanonicalType, preview.Error);
                return DomainResult.Failure(preview.Error);
            }

            BattleActionContext actionContext = CreateActionContext(
                ship,
                RotateShipCommand.CanonicalType,
                rotationDirection: direction,
                rotationSteps: steps);

            ActionInterceptionDecision decision = _session._rulePipeline.BeforeAction(actionContext);
            if (decision.IsBlocked)
            {
                RecordBlocked(shipId, RotateShipCommand.CanonicalType, decision);
                return DomainResult.Failure(decision.Reason!);
            }

            _ = ship.Rotate(direction, steps);
            _ = _rotatedShipsThisTick.Add(shipId);
            DrainEvents(ship.DomainEvents, ship.ClearDomainEvents, _tickEvents);
            NotifyActionCommitted(shipId, RotateShipCommand.CanonicalType, actionContext);
            return DomainResult.Success();
        }

        public DomainResult LaunchMissile(ShipId shipId, WeaponTypeId weaponTypeId)
        {
            DomainResult<SpaceShip> shipResult = TryGetOperationalShip(shipId, LaunchMissileCommand.CanonicalType);
            if (shipResult.IsFailure)
            {
                return DomainResult.Failure(shipResult.Error);
            }

            SpaceShip ship = shipResult.Value;
            if (!_session._weaponCatalog!.TryGet(weaponTypeId, out WeaponType? weaponType) || !weaponType.IsPublished)
            {
                DomainError weaponError = new DomainError(
                    "BattleSession.WeaponNotAvailable",
                    $"Weapon type '{weaponTypeId}' is not registered and published.");
                RecordRejected(shipId, LaunchMissileCommand.CanonicalType, weaponError);
                return DomainResult.Failure(weaponError);
            }

            (ShipId, WeaponTypeId) cooldownKey = (shipId, weaponTypeId);
            if (_session._weaponNextReadyTick.TryGetValue(cooldownKey, out long readyTick)
                && _session.CurrentTick < readyTick)
            {
                DomainError cooldownError = new DomainError(
                    "BattleSession.WeaponOnCooldown",
                    $"Weapon '{weaponTypeId}' on ship '{shipId}' is on cooldown until tick {readyTick}.");
                RecordRejected(shipId, LaunchMissileCommand.CanonicalType, cooldownError);
                return DomainResult.Failure(cooldownError);
            }

            BattleActionContext actionContext = CreateActionContext(
                ship,
                LaunchMissileCommand.CanonicalType,
                weaponTypeId: weaponTypeId);

            ActionInterceptionDecision decision = _session._rulePipeline.BeforeAction(actionContext);
            if (decision.IsBlocked)
            {
                RecordBlocked(shipId, LaunchMissileCommand.CanonicalType, decision);
                return DomainResult.Failure(decision.Reason!);
            }

            MissileEntity missile = ship.LaunchMissile(_session.NextDeterministicMissileId(), weaponType).Value;
            _session.RegisterMissile(missile);
            _session._weaponNextReadyTick[cooldownKey] = (long)_session.CurrentTick + weaponType.CooldownTicks + 1L;

            DrainEvents(ship.DomainEvents, ship.ClearDomainEvents, _tickEvents);
            NotifyActionCommitted(shipId, LaunchMissileCommand.CanonicalType, actionContext);
            return DomainResult.Success();
        }

        private void NotifyActionCommitted(ShipId shipId, string actionType, BattleActionContext actionContext)
        {
            try
            {
                _session._rulePipeline.AfterActionCommitted(actionContext);
            }
            catch (Exception ex)
            {
                _tickEvents.Add(new BattlePostCommitHookFailedEvent(
                    Guid.NewGuid(),
                    _tickTimestamp,
                    _session.Config.SessionId,
                    _session.CurrentTick,
                    _fleet.Id,
                    shipId,
                    actionType,
                    "BattleSession.PostCommitHookException",
                    $"Post-commit rule hook for '{actionType}' threw {ex.GetType().Name}: {ex.Message}"));
            }
        }

        private DomainResult<SpaceShip> TryGetOperationalShip(ShipId shipId, string actionType)
        {
            if (!_fleet.TryGetShip(shipId, out SpaceShip? ship))
            {
                DomainError unauthorized = new DomainError(
                    "BattleSession.UnauthorizedShipCommand",
                    $"Ship '{shipId}' does not belong to fleet '{_fleet.Id}'.");
                RecordRejected(shipId, actionType, unauthorized);
                return DomainResult.Failure<SpaceShip>(unauthorized);
            }

            if (!ship.IsAlive)
            {
                DomainError destroyed = new DomainError(
                    "SpaceShip.Destroyed",
                    $"Destroyed ship '{shipId}' cannot execute '{actionType}'.");
                RecordRejected(shipId, actionType, destroyed);
                return DomainResult.Failure<SpaceShip>(destroyed);
            }

            return DomainResult.Success(ship);
        }

        private BattleActionContext CreateActionContext(
            SpaceShip ship,
            string actionType,
            RotationDirection? rotationDirection = null,
            int rotationSteps = 0,
            WeaponTypeId? weaponTypeId = null)
        {
            return new BattleActionContext(
                _session.Config.SessionId,
                _session.CurrentTick,
                _fleet.Id,
                ship.Id,
                actionType,
                ship.ToTelemetry(),
                _tickTimestamp,
                _tickEvents.Add,
                rotationDirection,
                rotationSteps,
                weaponTypeId);
        }

        private void RecordBlocked(ShipId shipId, string actionType, ActionInterceptionDecision decision)
        {
            _tickEvents.Add(new BattleCommandBlockedEvent(
                Guid.NewGuid(),
                _tickTimestamp,
                _session.Config.SessionId,
                _session.CurrentTick,
                _fleet.Id,
                shipId,
                actionType,
                decision.BlockedByRuleId,
                decision.Reason!.Code,
                decision.Reason.Message));
        }

        private void RecordRejected(ShipId shipId, string actionType, DomainError error)
        {
            _tickEvents.Add(new BattleCommandRejectedEvent(
                Guid.NewGuid(),
                _tickTimestamp,
                _session.Config.SessionId,
                _session.CurrentTick,
                _fleet.Id,
                shipId,
                actionType,
                error.Code,
                error.Message));
        }
    }

    private sealed class TickPhaseContext : ITickPhaseContext
    {
        private readonly BattleSession _session;
        private readonly List<IDomainEvent> _tickEvents;
        private readonly Dictionary<ShipId, int> _pendingDamageByShip;
        private readonly Dictionary<MissileId, double>? _scheduledMissileImpactTimes;

        public TickPhaseContext(
            BattleSession session,
            TickPhase phase,
            DateTimeOffset occurredAtUtc,
            List<IDomainEvent> tickEvents,
            IReadOnlyList<ShipTickTrajectory> shipTrajectories,
            IReadOnlyList<MissileTickTrajectory> missileTrajectories,
            Dictionary<ShipId, int> pendingDamageByShip,
            Dictionary<MissileId, double>? scheduledMissileImpactTimes = null)
        {
            _session = session;
            Phase = phase;
            OccurredAtUtc = occurredAtUtc;
            _tickEvents = tickEvents;
            ShipTrajectories = shipTrajectories;
            MissileTrajectories = missileTrajectories;
            _pendingDamageByShip = pendingDamageByShip;
            _scheduledMissileImpactTimes = scheduledMissileImpactTimes;
        }

        public SessionId SessionId => _session.Config.SessionId;

        public int TickNumber => _session.CurrentTick;

        public TickPhase Phase { get; }

        public SectorBounds SectorBounds => _session.Config.SectorBounds;

        public DateTimeOffset OccurredAtUtc { get; }

        public IRandomSource RandomSource => _session._randomSource;

        public ICollisionDetector CollisionDetector => _session._collisionDetector;

        public IReadOnlyList<FleetAggregate> Fleets => _session._fleetsView;

        public IReadOnlyList<ShipTickTrajectory> ShipTrajectories { get; }

        public IReadOnlyList<MissileTickTrajectory> MissileTrajectories { get; }

        public bool TryGetScheduledMissileImpactTime(MissileId missileId, out double timeOfImpact)
        {
            if (_scheduledMissileImpactTimes is not null
                && _scheduledMissileImpactTimes.TryGetValue(missileId, out timeOfImpact))
            {
                return true;
            }

            timeOfImpact = default;
            return false;
        }

        public DomainResult QueueShipDamage(ShipId shipId, int rawDamage)
        {
            if (Phase != TickPhase.CollisionResolution)
            {
                return DomainResult.Failure(
                    "TickPhase.DamageNotAllowedInPhase",
                    $"Ship damage can only be queued during '{TickPhase.CollisionResolution}', not '{Phase}'.");
            }

            if (rawDamage <= 0)
            {
                return DomainResult.Failure(
                    "TickPhase.InvalidDamage",
                    "Queued ship damage must be strictly positive.");
            }

            if (!_session._shipsById.TryGetValue(shipId, out SpaceShip? ship) || !ship.IsAlive)
            {
                return DomainResult.Failure(
                    "TickPhase.ShipNotAvailable",
                    $"Ship '{shipId}' is not an operational ship in session '{SessionId}'.");
            }

            AddPendingDamage(_pendingDamageByShip, shipId, rawDamage);
            return DomainResult.Success();
        }

        public DomainResult DeactivateMissile(MissileId missileId, MissileDeactivationReason reason)
        {
            if (Phase != TickPhase.CollisionResolution)
            {
                return DomainResult.Failure(
                    "TickPhase.MissileDeactivationNotAllowedInPhase",
                    $"Missiles can only be deactivated during '{TickPhase.CollisionResolution}', not '{Phase}'.");
            }

            if (!_session._activeMissilesById.TryGetValue(missileId, out MissileEntity? missile) || !missile.IsActive)
            {
                return DomainResult.Failure(
                    "TickPhase.MissileNotAvailable",
                    $"Missile '{missileId}' is not active in session '{SessionId}'.");
            }

            DomainResult deactivation = missile.Deactivate(reason);
            if (deactivation.IsFailure)
            {
                return deactivation;
            }

            DrainEvents(missile.DomainEvents, missile.ClearDomainEvents, _tickEvents);
            return DomainResult.Success();
        }

        public void RecordDomainEvent(IDomainEvent domainEvent)
        {
            ArgumentNullException.ThrowIfNull(domainEvent);
            _tickEvents.Add(domainEvent);
        }
    }
}
