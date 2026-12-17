using System.Diagnostics.CodeAnalysis;

using SpaceBattle.BattleCore.Entities;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.Rules.Resources;

/// <summary>
/// In-memory registry of <see cref="ShipFuelTank"/> aggregates with O(1) lookup and canonical ShipId ordering.
/// </summary>
public sealed class ShipFuelRegistry : IShipFuelRegistry
{
    private readonly Dictionary<ShipId, ShipFuelTank> _tanks = [];

    public static DomainResult<ShipFuelRegistry> CreateForCompositions(
        IEnumerable<FleetComposition> compositions,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(compositions);
        ArgumentNullException.ThrowIfNull(timeProvider);

        ShipFuelRegistry registry = new();
        foreach (FleetComposition composition in compositions)
        {
            if (composition is null)
            {
                return DomainResult.Failure<ShipFuelRegistry>(
                    "FuelRegistry.NullComposition",
                    "Fleet composition collection cannot contain null elements.");
            }

            foreach (ShipPlacement placement in composition.Placements)
            {
                ShipFuelTank tank = ShipFuelTank
                    .CreateFull(placement.ShipId, placement.ShipClass.BaseFuelCapacity, timeProvider)
                    .Value;

                DomainResult registration = registry.Register(tank);
                if (registration.IsFailure)
                {
                    return DomainResult.Failure<ShipFuelRegistry>(registration.Error);
                }
            }
        }

        return DomainResult.Success(registry);
    }

    public DomainResult Register(ShipFuelTank tank)
    {
        ArgumentNullException.ThrowIfNull(tank);

        if (!_tanks.TryAdd(tank.ShipId, tank))
        {
            return DomainResult.Failure(
                "FuelRegistry.DuplicateShipId",
                $"Fuel tank for ship '{tank.ShipId}' is already registered.");
        }

        return DomainResult.Success();
    }

    public bool TryGet(ShipId shipId, [NotNullWhen(true)] out ShipFuelTank? tank)
    {
        return _tanks.TryGetValue(shipId, out tank);
    }

    public IReadOnlyList<ShipFuelTank> GetAll()
    {
        return Array.AsReadOnly(_tanks.Values
            .OrderBy(static tank => tank.ShipId)
            .ToArray());
    }
}
