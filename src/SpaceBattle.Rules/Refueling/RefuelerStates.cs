using SpaceBattle.BattleCore.Entities;
using SpaceBattle.Rules.Resources;

namespace SpaceBattle.Rules.Refueling;

/// <summary>
/// Stateless flyweight instances of the polymorphic refueler FSM states (Flow 4.6, HS-8; State Pattern, zero switch).
/// </summary>
public static class RefuelerStates
{
    public static readonly IRefuelerState Idle = new IdleRefuelerState();

    public static readonly IRefuelerState Approaching = new ApproachingRefuelerState();

    public static readonly IRefuelerState Docking = new DockingRefuelerState();

    public static readonly IRefuelerState Transferring = new TransferringRefuelerState();

    public static readonly IRefuelerState Cooldown = new CooldownRefuelerState();

    private sealed class IdleRefuelerState : IRefuelerState
    {
        public RefuelerStateKind Kind => RefuelerStateKind.Idle;

        public IRefuelerState Execute(RefuelerStepContext stepContext)
        {
            RefuelerUnit unit = stepContext.Unit;
            if (unit.FuelReserve == 0)
            {
                return Idle;
            }

            IReadOnlyList<RefuelingTargetCandidate> candidates = stepContext.BuildAvailableCandidates();
            RefuelingTargetCandidate? selected = stepContext.TargetSelector.SelectTarget(unit, candidates);
            if (selected is null)
            {
                return Idle;
            }

            unit.AssignTarget(selected.ShipId);
            stepContext.RecordEvent(new RefuelerTargetAcquiredEvent(
                Guid.NewGuid(),
                stepContext.OccurredAtUtc,
                stepContext.SessionId,
                stepContext.TickNumber,
                unit.Id,
                unit.FleetId,
                selected.ShipId,
                selected.Distance));

            return selected.Distance <= unit.Configuration.DockingRadius
                ? Docking
                : Approaching;
        }
    }

    private sealed class ApproachingRefuelerState : IRefuelerState
    {
        public RefuelerStateKind Kind => RefuelerStateKind.Approaching;

        public IRefuelerState Execute(RefuelerStepContext stepContext)
        {
            if (!stepContext.TryResolveActiveTarget(
                out SpaceShip? targetShip,
                out _,
                out RefuelerAbortReason abortReason))
            {
                stepContext.AbortTarget(abortReason, putTargetOnCooldown: false);
                return Idle;
            }

            RefuelerUnit unit = stepContext.Unit;
            _ = unit.MoveTowards(targetShip.Position, stepContext.SectorBounds);
            stepContext.DrainUnitEvents();

            double distance = unit.Position.DistanceTo(targetShip.Position);
            if (distance <= unit.Configuration.DockingRadius)
            {
                return Docking;
            }

            if (unit.RecordApproachMiss())
            {
                stepContext.AbortTarget(RefuelerAbortReason.ApproachTimeout, putTargetOnCooldown: true);
                return Cooldown;
            }

            return Approaching;
        }
    }

    private sealed class DockingRefuelerState : IRefuelerState
    {
        public RefuelerStateKind Kind => RefuelerStateKind.Docking;

        public IRefuelerState Execute(RefuelerStepContext stepContext)
        {
            if (!stepContext.TryResolveActiveTarget(
                out SpaceShip? targetShip,
                out _,
                out RefuelerAbortReason abortReason))
            {
                stepContext.AbortTarget(abortReason, putTargetOnCooldown: false);
                return Idle;
            }

            RefuelerUnit unit = stepContext.Unit;
            double distance = unit.Position.DistanceTo(targetShip.Position);

            if (distance > unit.Configuration.DockingRadius)
            {
                if (unit.RecordApproachMiss())
                {
                    stepContext.AbortTarget(RefuelerAbortReason.OutOfRange, putTargetOnCooldown: true);
                    return Cooldown;
                }

                return Approaching;
            }

            // Smooth station-keeping while docked so moving friendly starfighters stay inside docking range.
            if (distance > unit.Configuration.DockingRadius * 0.5)
            {
                _ = unit.MoveTowards(targetShip.Position, stepContext.SectorBounds);
                stepContext.DrainUnitEvents();
                distance = unit.Position.DistanceTo(targetShip.Position);
            }

            stepContext.RecordEvent(new RefuelerDockedEvent(
                Guid.NewGuid(),
                stepContext.OccurredAtUtc,
                stepContext.SessionId,
                stepContext.TickNumber,
                unit.Id,
                unit.FleetId,
                targetShip.Id,
                distance,
                unit.Configuration.DockingRadius));

            return Transferring;
        }
    }

    private sealed class TransferringRefuelerState : IRefuelerState
    {
        public RefuelerStateKind Kind => RefuelerStateKind.Transferring;

        public IRefuelerState Execute(RefuelerStepContext stepContext)
        {
            if (!stepContext.TryResolveActiveTarget(
                out SpaceShip? targetShip,
                out ShipFuelTank? targetTank,
                out RefuelerAbortReason abortReason))
            {
                stepContext.AbortTarget(abortReason, putTargetOnCooldown: false);
                return Idle;
            }

            RefuelerUnit unit = stepContext.Unit;
            double distance = unit.Position.DistanceTo(targetShip.Position);
            if (distance > unit.Configuration.DockingRadius)
            {
                stepContext.AbortTarget(RefuelerAbortReason.OutOfRange, putTargetOnCooldown: true);
                return Cooldown;
            }

            if (distance > unit.Configuration.DockingRadius * 0.5)
            {
                _ = unit.MoveTowards(targetShip.Position, stepContext.SectorBounds);
                stepContext.DrainUnitEvents();
                distance = unit.Position.DistanceTo(targetShip.Position);
            }

            int transferred = unit.TransferFuelTo(targetTank, distance).Value;
            stepContext.DrainTankEvents(targetTank);
            stepContext.TryResupplyTargetAmmo(targetShip.Id);

            stepContext.RecordEvent(new RefuelerFuelTransferredEvent(
                Guid.NewGuid(),
                stepContext.OccurredAtUtc,
                stepContext.SessionId,
                stepContext.TickNumber,
                unit.Id,
                unit.FleetId,
                targetShip.Id,
                transferred,
                unit.FuelReserve,
                targetTank.Balance,
                targetTank.Capacity,
                distance));

            unit.FinishTransferCycle();
            return Cooldown;
        }
    }

    private sealed class CooldownRefuelerState : IRefuelerState
    {
        public RefuelerStateKind Kind => RefuelerStateKind.Cooldown;

        public IRefuelerState Execute(RefuelerStepContext stepContext)
        {
            return stepContext.Unit.TickCooldown()
                ? Idle
                : Cooldown;
        }
    }
}
