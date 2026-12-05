using SpaceBattle.BattleCore.Abstractions;
using SpaceBattle.BattleCore.Entities;
using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Policies;

/// <summary>
/// Standard sensor policy computing enemy ships and active missiles within vision radius of any alive friendly ship
/// on configured periodic tick intervals (Flow 3.12).
/// </summary>
public sealed class PeriodicSensorPolicy : ISensorVisibilityPolicy
{
    private readonly List<IDomainEvent> _domainEvents = [];
    private readonly TimeProvider _timeProvider;

    private PeriodicSensorPolicy(SensorProfile profile, TimeProvider timeProvider)
    {
        Profile = profile;
        _timeProvider = timeProvider;
    }

    public SensorProfile Profile { get; private set; }

    public IReadOnlyList<IDomainEvent> DomainEvents => _domainEvents;

    public static DomainResult<PeriodicSensorPolicy> Create(SensorProfile profile, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);

        if (!profile.IsInitialized)
        {
            return DomainResult.Failure<PeriodicSensorPolicy>(
                "SensorPolicy.UninitializedProfile",
                "SensorProfile must be initialized.");
        }

        PeriodicSensorPolicy policy = new(profile, timeProvider);
        policy.RecordConfiguredEvent(profile);
        return DomainResult.Success(policy);
    }

    public DomainResult Configure(SensorProfile profile)
    {
        if (!profile.IsInitialized)
        {
            return DomainResult.Failure(
                "SensorPolicy.UninitializedProfile",
                "SensorProfile must be initialized.");
        }

        Profile = profile;
        RecordConfiguredEvent(profile);
        return DomainResult.Success();
    }

    public bool ShouldRecalculate(int tickNumber)
    {
        return Profile.ShouldRefreshOnTick(tickNumber);
    }

    public DomainResult<FleetVisibilitySnapshot> ComputeVisibility(
        FleetAggregate observerFleet,
        IReadOnlyList<FleetAggregate> allFleets,
        IReadOnlyList<MissileEntity> activeMissiles,
        int tickNumber)
    {
        ArgumentNullException.ThrowIfNull(observerFleet);
        ArgumentNullException.ThrowIfNull(allFleets);
        ArgumentNullException.ThrowIfNull(activeMissiles);

        if (tickNumber < 0)
        {
            return DomainResult.Failure<FleetVisibilitySnapshot>(
                "SensorPolicy.NegativeTick",
                "Tick number cannot be negative.");
        }

        foreach (FleetAggregate fleet in allFleets)
        {
            if (fleet is null)
            {
                return DomainResult.Failure<FleetVisibilitySnapshot>(
                    "SensorPolicy.NullFleet",
                    "Fleet list cannot contain null elements.");
            }
        }

        foreach (MissileEntity missile in activeMissiles)
        {
            if (missile is null)
            {
                return DomainResult.Failure<FleetVisibilitySnapshot>(
                    "SensorPolicy.NullMissile",
                    "Missile list cannot contain null elements.");
            }
        }

        IReadOnlyList<SpaceShip> observerShips = observerFleet.GetAliveShips();
        if (observerShips.Count == 0)
        {
            return DomainResult.Success(new FleetVisibilitySnapshot(
                observerFleet.Id,
                tickNumber,
                Array.Empty<ShipTelemetry>(),
                Array.Empty<MissileTelemetry>()));
        }

        double visionRadiusSquared = Profile.VisionRadius * Profile.VisionRadius;

        List<ShipTelemetry> visibleEnemies = [];
        foreach (FleetAggregate fleet in allFleets)
        {
            if (fleet.Id == observerFleet.Id)
            {
                continue;
            }

            foreach (SpaceShip candidate in fleet.Ships)
            {
                if (!candidate.IsAlive)
                {
                    continue;
                }

                if (IsWithinVision(candidate.Position, observerShips, visionRadiusSquared))
                {
                    visibleEnemies.Add(candidate.ToTelemetry());
                }
            }
        }

        List<MissileTelemetry> visibleMissiles = [];
        foreach (MissileEntity missile in activeMissiles)
        {
            if (!missile.IsActive)
            {
                continue;
            }

            if (IsWithinVision(missile.Position, observerShips, visionRadiusSquared))
            {
                visibleMissiles.Add(missile.ToTelemetry());
            }
        }

        visibleEnemies.Sort(static (left, right) => left.Id.CompareTo(right.Id));
        visibleMissiles.Sort(static (left, right) => left.Id.CompareTo(right.Id));

        return DomainResult.Success(new FleetVisibilitySnapshot(
            observerFleet.Id,
            tickNumber,
            visibleEnemies,
            visibleMissiles));
    }

    public void ClearDomainEvents()
    {
        _domainEvents.Clear();
    }

    private static bool IsWithinVision(
        Vector2D targetPosition,
        IReadOnlyList<SpaceShip> observerShips,
        double visionRadiusSquared)
    {
        for (int i = 0; i < observerShips.Count; i++)
        {
            if (observerShips[i].Position.DistanceSquaredTo(targetPosition) <= visionRadiusSquared)
            {
                return true;
            }
        }

        return false;
    }

    private void RecordConfiguredEvent(SensorProfile profile)
    {
        _domainEvents.Add(new SensorProfileConfiguredEvent(
            Guid.NewGuid(),
            _timeProvider.GetUtcNow(),
            profile));
    }
}
