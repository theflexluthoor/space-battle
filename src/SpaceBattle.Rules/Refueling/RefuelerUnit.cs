using System.Text.Json.Serialization;

using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;
using SpaceBattle.Rules.Resources;

namespace SpaceBattle.Rules.Refueling;

/// <summary>
/// Aggregate root representing a fleet support refueler unit with onboard fuel reserve,
/// strict docking envelope <c>Dist &lt;= R_dock</c>, per-target cooldown tracking (HS-8),
/// and polymorphic <see cref="IRefuelerState"/> execution (Flow 4.6).
/// </summary>
public sealed class RefuelerUnit
{
    private readonly List<IDomainEvent> _domainEvents = [];
    private readonly Dictionary<ShipId, long> _targetCooldownUntilTick = [];
    private readonly TimeProvider _timeProvider;
    private IRefuelerState _state;

    private RefuelerUnit(
        RefuelerId id,
        FleetId fleetId,
        Vector2D initialPosition,
        RefuelerConfig configuration,
        int initialFuelReserve,
        TimeProvider timeProvider)
    {
        Id = id;
        FleetId = fleetId;
        Position = initialPosition;
        Configuration = configuration;
        FuelReserve = initialFuelReserve;
        _state = RefuelerStates.Idle;
        _timeProvider = timeProvider;
    }

    public RefuelerId Id { get; }

    public FleetId FleetId { get; }

    public RefuelerConfig Configuration { get; }

    public Vector2D Position { get; private set; }

    public int FuelReserve { get; private set; }

    public RefuelerStateKind StateKind => _state.Kind;

    public ShipId? CurrentTargetShipId { get; private set; }

    public int ApproachTicksElapsed { get; private set; }

    public int CooldownRemainingTicks { get; private set; }

    public int TotalFuelTransferred { get; private set; }

    public int CompletedTransfersCount { get; private set; }

    public int AbortedAttemptsCount { get; private set; }

    [JsonIgnore]
    public IReadOnlyList<IDomainEvent> DomainEvents => Array.AsReadOnly(_domainEvents.ToArray());

    public static DomainResult<RefuelerUnit> Create(
        RefuelerId id,
        FleetId fleetId,
        Vector2D initialPosition,
        RefuelerConfig configuration,
        int initialFuelReserve,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);

        if (id.IsEmpty)
        {
            return DomainResult.Failure<RefuelerUnit>(
                "Refueler.EmptyId",
                "Refueler identifier cannot be empty.");
        }

        if (fleetId.IsEmpty)
        {
            return DomainResult.Failure<RefuelerUnit>(
                "Refueler.EmptyFleetId",
                "Allied FleetId cannot be empty.");
        }

        if (!configuration.IsInitialized)
        {
            return DomainResult.Failure<RefuelerUnit>(
                "Refueler.UninitializedConfig",
                "RefuelerConfig must be initialized.");
        }

        if (initialFuelReserve < 0 || initialFuelReserve > configuration.FuelCapacity)
        {
            return DomainResult.Failure<RefuelerUnit>(
                "Refueler.InvalidInitialFuel",
                $"Initial fuel reserve ({initialFuelReserve}) must lie within [0, {configuration.FuelCapacity}].");
        }

        return DomainResult.Success(new RefuelerUnit(
            id,
            fleetId,
            initialPosition,
            configuration,
            initialFuelReserve,
            timeProvider));
    }

    public static DomainResult<RefuelerUnit> CreateFull(
        RefuelerId id,
        FleetId fleetId,
        Vector2D initialPosition,
        RefuelerConfig configuration,
        TimeProvider timeProvider)
    {
        return Create(id, fleetId, initialPosition, configuration, configuration.FuelCapacity, timeProvider);
    }

    public bool IsTargetOnCooldown(ShipId shipId, int currentTick)
    {
        return _targetCooldownUntilTick.TryGetValue(shipId, out long cooldownUntilTick)
            && currentTick <= cooldownUntilTick;
    }

    public DomainResult<bool> MoveTowards(Vector2D targetPosition, SectorBounds bounds)
    {
        if (!bounds.IsInitialized)
        {
            return DomainResult.Failure<bool>(
                "Refueler.InvalidSectorBounds",
                "SectorBounds must be initialized.");
        }

        double distance = Position.DistanceTo(targetPosition);
        if (distance == 0.0)
        {
            return DomainResult.Success(false);
        }

        Vector2D rawDestination;
        if (distance <= Configuration.Speed)
        {
            rawDestination = targetPosition;
        }
        else
        {
            double stepFraction = Configuration.Speed / distance;
            Vector2D step = targetPosition.Subtract(Position).Multiply(stepFraction).Value;
            rawDestination = Position.Add(step);
        }

        Vector2D clampedDestination = Vector2D.Create(
            Math.Clamp(rawDestination.X, bounds.MinX, bounds.MaxX),
            Math.Clamp(rawDestination.Y, bounds.MinY, bounds.MaxY)).Value;

        if (clampedDestination == Position)
        {
            return DomainResult.Success(false);
        }

        Vector2D previous = Position;
        Position = clampedDestination;

        _domainEvents.Add(new RefuelerMovedEvent(
            Guid.NewGuid(),
            _timeProvider.GetUtcNow(),
            Id,
            FleetId,
            previous,
            Position));

        return DomainResult.Success(true);
    }

    public DomainResult<int> TransferFuelTo(ShipFuelTank targetTank, double distanceToTarget)
    {
        ArgumentNullException.ThrowIfNull(targetTank);

        if (!double.IsFinite(distanceToTarget) || distanceToTarget < 0.0)
        {
            return DomainResult.Failure<int>(
                "Refueler.InvalidDistance",
                "Distance to target must be a finite non-negative number.");
        }

        if (distanceToTarget > Configuration.DockingRadius)
        {
            return DomainResult.Failure<int>(
                "Refueler.OutOfDockingRange",
                $"Cannot transfer fuel at distance {distanceToTarget} exceeding R_dock ({Configuration.DockingRadius}).");
        }

        if (FuelReserve == 0)
        {
            return DomainResult.Failure<int>(
                "Refueler.EmptyReserve",
                $"Refueler '{Id}' has no fuel remaining to transfer.");
        }

        if (targetTank.RemainingCapacity == 0)
        {
            return DomainResult.Failure<int>(
                "Refueler.TargetTankFull",
                $"Target ship '{targetTank.ShipId}' fuel tank is already full.");
        }

        int transferAmount = Math.Min(
            Configuration.TransferPortion,
            Math.Min(FuelReserve, targetTank.RemainingCapacity));

        _ = targetTank.Refill(transferAmount);
        FuelReserve -= transferAmount;
        TotalFuelTransferred += transferAmount;
        CompletedTransfersCount++;

        return DomainResult.Success(transferAmount);
    }

    public RefuelerTelemetry ToTelemetry()
    {
        return new RefuelerTelemetry(
            Id,
            FleetId,
            Position,
            FuelReserve,
            Configuration.FuelCapacity,
            StateKind,
            CurrentTargetShipId,
            ApproachTicksElapsed,
            CooldownRemainingTicks,
            TotalFuelTransferred,
            CompletedTransfersCount,
            AbortedAttemptsCount);
    }

    public void ClearDomainEvents()
    {
        _domainEvents.Clear();
    }

    internal void ExecuteStep(RefuelerStepContext stepContext)
    {
        _state = _state.Execute(stepContext);
    }

    internal void AssignTarget(ShipId targetShipId)
    {
        CurrentTargetShipId = targetShipId;
        ApproachTicksElapsed = 0;
    }

    internal bool RecordApproachMiss()
    {
        ApproachTicksElapsed++;
        return ApproachTicksElapsed >= Configuration.MaxApproachTicks;
    }

    internal void AbortCurrentAttempt(int currentTick, bool putTargetOnCooldown)
    {
        AbortedAttemptsCount++;

        if (putTargetOnCooldown)
        {
            _targetCooldownUntilTick[CurrentTargetShipId!.Value] = (long)currentTick + Configuration.CooldownTicks + 1L;
            CooldownRemainingTicks = 1;
        }
        else
        {
            CooldownRemainingTicks = 0;
        }

        CurrentTargetShipId = null;
        ApproachTicksElapsed = 0;
    }

    internal void FinishTransferCycle()
    {
        CurrentTargetShipId = null;
        ApproachTicksElapsed = 0;
        CooldownRemainingTicks = Configuration.CooldownTicks;
    }

    internal bool TickCooldown()
    {
        CooldownRemainingTicks--;
        return CooldownRemainingTicks == 0;
    }
}
