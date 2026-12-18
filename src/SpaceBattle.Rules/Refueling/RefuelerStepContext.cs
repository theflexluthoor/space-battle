using System.Diagnostics.CodeAnalysis;

using SpaceBattle.BattleCore.Entities;
using SpaceBattle.BattleCore.Extensions;
using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Rules.Resources;

namespace SpaceBattle.Rules.Refueling;

/// <summary>
/// Per-tick execution context passed to polymorphic <see cref="IRefuelerState"/> implementations,
/// mediating cleanly between <see cref="RefuelerUnit"/>, allied <see cref="FleetAggregate"/>,
/// <see cref="IShipFuelRegistry"/>, and <see cref="IRefuelingTargetSelector"/> (Flow 4.6, HS-8).
/// </summary>
public sealed class RefuelerStepContext
{
    private readonly ITickPhaseContext _tickContext;
    private readonly FleetAggregate? _alliedFleet;
    private readonly IReadOnlySet<ShipId> _reservedTargets;
    private readonly IShipAmmoRegistry? _ammoRegistry;
    private readonly int _ammoResupplyPerTransfer;

    internal RefuelerStepContext(
        ITickPhaseContext tickContext,
        RefuelerUnit unit,
        FleetAggregate? alliedFleet,
        IShipFuelRegistry fuelRegistry,
        IRefuelingTargetSelector targetSelector,
        IReadOnlySet<ShipId> reservedTargets,
        IShipAmmoRegistry? ammoRegistry = null,
        int ammoResupplyPerTransfer = 0)
    {
        _tickContext = tickContext;
        Unit = unit;
        _alliedFleet = alliedFleet;
        FuelRegistry = fuelRegistry;
        TargetSelector = targetSelector;
        _reservedTargets = reservedTargets;
        _ammoRegistry = ammoRegistry;
        _ammoResupplyPerTransfer = ammoResupplyPerTransfer;
    }

    public RefuelerUnit Unit { get; }

    public IShipFuelRegistry FuelRegistry { get; }

    public IRefuelingTargetSelector TargetSelector { get; }

    public SessionId SessionId => _tickContext.SessionId;

    public int TickNumber => _tickContext.TickNumber;

    public DateTimeOffset OccurredAtUtc => _tickContext.OccurredAtUtc;

    public SectorBounds SectorBounds => _tickContext.SectorBounds;

    public IReadOnlyList<RefuelingTargetCandidate> BuildAvailableCandidates()
    {
        if (_alliedFleet is null)
        {
            return [];
        }

        IReadOnlyList<SpaceShip> ships = _alliedFleet.Ships;
        List<RefuelingTargetCandidate> candidates = [];

        for (int i = 0; i < ships.Count; i++)
        {
            SpaceShip ship = ships[i];
            if (!ship.IsAlive
                || Unit.IsTargetOnCooldown(ship.Id, TickNumber)
                || _reservedTargets.Contains(ship.Id))
            {
                continue;
            }

            if (!FuelRegistry.TryGet(ship.Id, out ShipFuelTank? tank)
                || tank.Capacity == 0
                || tank.RemainingCapacity == 0)
            {
                continue;
            }

            double distance = Unit.Position.DistanceTo(ship.Position);
            candidates.Add(new RefuelingTargetCandidate(
                ship.Id,
                ship.FleetId,
                ship.Position,
                tank.Balance,
                tank.Capacity,
                distance));
        }

        return candidates;
    }

    public bool TryResolveActiveTarget(
        [NotNullWhen(true)] out SpaceShip? targetShip,
        [NotNullWhen(true)] out ShipFuelTank? targetTank,
        out RefuelerAbortReason abortReason)
    {
        targetShip = null;
        targetTank = null;

        if (Unit.FuelReserve == 0)
        {
            abortReason = RefuelerAbortReason.RefuelerEmpty;
            return false;
        }

        ShipId targetShipId = Unit.CurrentTargetShipId!.Value;
        if (_alliedFleet is null || !_alliedFleet.TryGetShip(targetShipId, out SpaceShip? found) || !found.IsAlive)
        {
            abortReason = RefuelerAbortReason.TargetDestroyed;
            return false;
        }

        if (!FuelRegistry.TryGet(targetShipId, out ShipFuelTank? tank) || tank.RemainingCapacity == 0)
        {
            abortReason = RefuelerAbortReason.TargetNoLongerNeedsFuel;
            return false;
        }

        targetShip = found;
        targetTank = tank;
        abortReason = default;
        return true;
    }

    public void TryResupplyTargetAmmo(ShipId targetShipId)
    {
        if (_ammoRegistry is not null
            && _ammoResupplyPerTransfer > 0
            && _ammoRegistry.TryGet(targetShipId, out ShipAmmoBay? ammoBay))
        {
            _ = ammoBay.Refill(_ammoResupplyPerTransfer);
        }
    }

    public void AbortTarget(RefuelerAbortReason reason, bool putTargetOnCooldown)
    {
        ShipId targetShipId = Unit.CurrentTargetShipId!.Value;
        int approachTicks = Unit.ApproachTicksElapsed;

        RecordEvent(new RefuelerApproachAbortedEvent(
            Guid.NewGuid(),
            OccurredAtUtc,
            SessionId,
            TickNumber,
            Unit.Id,
            Unit.FleetId,
            targetShipId,
            reason,
            approachTicks));

        Unit.AbortCurrentAttempt(TickNumber, putTargetOnCooldown);
    }

    public void DrainUnitEvents()
    {
        IReadOnlyList<IDomainEvent> events = Unit.DomainEvents;
        for (int i = 0; i < events.Count; i++)
        {
            _tickContext.RecordDomainEvent(events[i]);
        }

        Unit.ClearDomainEvents();
    }

    public void DrainTankEvents(ShipFuelTank targetTank)
    {
        IReadOnlyList<IDomainEvent> events = targetTank.DomainEvents;
        for (int i = 0; i < events.Count; i++)
        {
            _tickContext.RecordDomainEvent(events[i]);
        }

        targetTank.ClearDomainEvents();
    }

    public void RecordEvent(IDomainEvent domainEvent)
    {
        _tickContext.RecordDomainEvent(domainEvent);
    }
}
