using System.Diagnostics.CodeAnalysis;

using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.Rules.Resources;

/// <summary>
/// Immutable canonically ordered Read Model summarizing fuel and ammunition reserves across all tracked ships
/// (Flows 4.1-4.3; Context 6 telemetry support).
/// </summary>
public sealed record ShipResourcesSummary
{
    private readonly ShipResourceEntry[] _ships;
    private readonly Dictionary<ShipId, ShipResourceEntry> _entriesByShip;

    private ShipResourcesSummary(
        ShipResourceEntry[] ships,
        Dictionary<ShipId, ShipResourceEntry> entriesByShip,
        int totalFuelBalance,
        int totalAmmoCount)
    {
        _ships = ships;
        _entriesByShip = entriesByShip;
        TotalFuelBalance = totalFuelBalance;
        TotalAmmoCount = totalAmmoCount;
    }

    public IReadOnlyList<ShipResourceEntry> Ships => _ships;

    public int TotalFuelBalance { get; }

    public int TotalAmmoCount { get; }

    public static ShipResourcesSummary Capture(
        IShipFuelRegistry? fuelRegistry = null,
        IShipAmmoRegistry? ammoRegistry = null)
    {
        SortedSet<ShipId> shipIds = [];

        if (fuelRegistry is not null)
        {
            IReadOnlyList<ShipFuelTank> tanks = fuelRegistry.GetAll();
            for (int i = 0; i < tanks.Count; i++)
            {
                _ = shipIds.Add(tanks[i].ShipId);
            }
        }

        if (ammoRegistry is not null)
        {
            IReadOnlyList<ShipAmmoBay> bays = ammoRegistry.GetAll();
            for (int i = 0; i < bays.Count; i++)
            {
                _ = shipIds.Add(bays[i].ShipId);
            }
        }

        ShipResourceEntry[] entries = new ShipResourceEntry[shipIds.Count];
        Dictionary<ShipId, ShipResourceEntry> lookup = new(shipIds.Count);
        int totalFuel = 0;
        int totalAmmo = 0;
        int index = 0;

        foreach (ShipId shipId in shipIds)
        {
            int? fuelBalance = null;
            int? fuelCapacity = null;
            if (fuelRegistry is not null && fuelRegistry.TryGet(shipId, out ShipFuelTank? tank))
            {
                fuelBalance = tank.Balance;
                fuelCapacity = tank.Capacity;
                totalFuel += tank.Balance;
            }

            int? ammoCount = null;
            int? ammoCapacity = null;
            if (ammoRegistry is not null && ammoRegistry.TryGet(shipId, out ShipAmmoBay? bay))
            {
                ammoCount = bay.Count;
                ammoCapacity = bay.Capacity;
                totalAmmo += bay.Count;
            }

            ShipResourceEntry entry = new(shipId, fuelBalance, fuelCapacity, ammoCount, ammoCapacity);
            entries[index++] = entry;
            lookup.Add(shipId, entry);
        }

        return new ShipResourcesSummary(entries, lookup, totalFuel, totalAmmo);
    }

    public bool TryGetShip(ShipId shipId, [NotNullWhen(true)] out ShipResourceEntry? entry)
    {
        return _entriesByShip.TryGetValue(shipId, out entry);
    }
}
