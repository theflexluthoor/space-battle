using System.Diagnostics.CodeAnalysis;

using SpaceBattle.BattleCore.Entities;
using SpaceBattle.BattleCore.Extensions;
using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;
using SpaceBattle.Rules.Resources;

namespace SpaceBattle.Rules.Refueling;

/// <summary>
/// Mediator coordinating refueler units, <see cref="IShipFuelRegistry"/>, and <see cref="IRefuelingTargetSelector"/>
/// in deterministic canonical <see cref="RefuelerId"/> order (Flow 4.6, HS-8; Mediator + Strategy + State).
/// </summary>
public sealed class RefuelerAutopilot
{
    private readonly List<RefuelerUnit> _units = [];
    private readonly Dictionary<RefuelerId, RefuelerUnit> _unitsById = [];

    public RefuelerAutopilot(
        IShipFuelRegistry fuelRegistry,
        IRefuelingTargetSelector targetSelector)
    {
        ArgumentNullException.ThrowIfNull(fuelRegistry);
        ArgumentNullException.ThrowIfNull(targetSelector);

        FuelRegistry = fuelRegistry;
        TargetSelector = targetSelector;
    }

    public IShipFuelRegistry FuelRegistry { get; }

    public IRefuelingTargetSelector TargetSelector { get; }

    public IReadOnlyList<RefuelerUnit> Units => Array.AsReadOnly(_units.ToArray());

    public DomainResult RegisterUnit(RefuelerUnit unit)
    {
        ArgumentNullException.ThrowIfNull(unit);

        if (!_unitsById.TryAdd(unit.Id, unit))
        {
            return DomainResult.Failure(
                "RefuelerAutopilot.DuplicateRefuelerId",
                $"Refueler '{unit.Id}' is already registered.");
        }

        _units.Add(unit);
        _units.Sort(static (left, right) => left.Id.CompareTo(right.Id));
        return DomainResult.Success();
    }

    public bool TryGetUnit(RefuelerId refuelerId, [NotNullWhen(true)] out RefuelerUnit? unit)
    {
        return _unitsById.TryGetValue(refuelerId, out unit);
    }

    public void Advance(ITickPhaseContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (_units.Count == 0)
        {
            return;
        }

        Dictionary<FleetId, FleetAggregate> fleetsById = new(context.Fleets.Count);
        for (int f = 0; f < context.Fleets.Count; f++)
        {
            FleetAggregate fleet = context.Fleets[f];
            fleetsById[fleet.Id] = fleet;
        }

        for (int i = 0; i < _units.Count; i++)
        {
            RefuelerUnit unit = _units[i];
            _ = fleetsById.TryGetValue(unit.FleetId, out FleetAggregate? alliedFleet);

            RefuelerStepContext stepContext = new(context, unit, alliedFleet, FuelRegistry, TargetSelector);
            unit.ExecuteStep(stepContext);

            IReadOnlyList<IDomainEvent> unitEvents = unit.DomainEvents;
            for (int e = 0; e < unitEvents.Count; e++)
            {
                context.RecordDomainEvent(unitEvents[e]);
            }

            unit.ClearDomainEvents();
        }
    }

    public RefuelingServiceMonitor CaptureMonitor(int tickNumber)
    {
        return RefuelingServiceMonitor.Capture(this, tickNumber);
    }
}
