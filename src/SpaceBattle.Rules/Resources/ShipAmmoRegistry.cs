using System.Diagnostics.CodeAnalysis;

using SpaceBattle.BattleCore.Entities;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.Rules.Resources;

/// <summary>
/// In-memory registry of <see cref="ShipAmmoBay"/> aggregates with O(1) lookup and canonical ShipId ordering.
/// </summary>
public sealed class ShipAmmoRegistry : IShipAmmoRegistry
{
    private readonly Dictionary<ShipId, ShipAmmoBay> _bays = [];

    public static DomainResult<ShipAmmoRegistry> CreateForCompositions(
        IEnumerable<FleetComposition> compositions,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(compositions);
        ArgumentNullException.ThrowIfNull(timeProvider);

        ShipAmmoRegistry registry = new();
        foreach (FleetComposition composition in compositions)
        {
            if (composition is null)
            {
                return DomainResult.Failure<ShipAmmoRegistry>(
                    "AmmoRegistry.NullComposition",
                    "Fleet composition collection cannot contain null elements.");
            }

            foreach (ShipPlacement placement in composition.Placements)
            {
                ShipAmmoBay ammoBay = ShipAmmoBay
                    .CreateFull(placement.ShipId, placement.ShipClass.BaseAmmoCapacity, timeProvider)
                    .Value;

                DomainResult registration = registry.Register(ammoBay);
                if (registration.IsFailure)
                {
                    return DomainResult.Failure<ShipAmmoRegistry>(registration.Error);
                }
            }
        }

        return DomainResult.Success(registry);
    }

    public DomainResult Register(ShipAmmoBay ammoBay)
    {
        ArgumentNullException.ThrowIfNull(ammoBay);

        if (!_bays.TryAdd(ammoBay.ShipId, ammoBay))
        {
            return DomainResult.Failure(
                "AmmoRegistry.DuplicateShipId",
                $"Ammo bay for ship '{ammoBay.ShipId}' is already registered.");
        }

        return DomainResult.Success();
    }

    public bool TryGet(ShipId shipId, [NotNullWhen(true)] out ShipAmmoBay? ammoBay)
    {
        return _bays.TryGetValue(shipId, out ammoBay);
    }

    public IReadOnlyList<ShipAmmoBay> GetAll()
    {
        return Array.AsReadOnly(_bays.Values
            .OrderBy(static bay => bay.ShipId)
            .ToArray());
    }
}
