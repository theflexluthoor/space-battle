using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;

using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.Rules.Resources;

/// <summary>
/// Immutable canonically ordered Read Model summarizing fuel and ammunition reserves across all tracked ships
/// (Flows 4.1-4.3; Context 6 telemetry support).
/// </summary>
[JsonConverter(typeof(ShipResourcesSummaryJsonConverter))]
public sealed record ShipResourcesSummary
{
    private readonly ReadOnlyCollection<ShipResourceEntry> _shipsView;
    private readonly Dictionary<ShipId, ShipResourceEntry> _entriesByShip;

    private ShipResourcesSummary(
        ShipResourceEntry[] ships,
        Dictionary<ShipId, ShipResourceEntry> entriesByShip,
        long totalFuelBalance,
        long totalAmmoCount)
    {
        _shipsView = Array.AsReadOnly(ships);
        _entriesByShip = entriesByShip;
        TotalFuelBalance = totalFuelBalance;
        TotalAmmoCount = totalAmmoCount;
    }

    public IReadOnlyList<ShipResourceEntry> Ships => _shipsView;

    [JsonIgnore]
    public long TotalFuelBalance { get; }

    [JsonIgnore]
    public long TotalAmmoCount { get; }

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
        long totalFuel = 0;
        long totalAmmo = 0;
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

    internal static DomainResult<ShipResourcesSummary> Restore(IReadOnlyList<ShipResourceEntry>? entries)
    {
        if (entries is null)
        {
            return DomainResult.Failure<ShipResourcesSummary>(
                "ShipResourcesSummary.NullShips",
                "Ships collection cannot be null.");
        }

        ShipResourceEntry[] copy = new ShipResourceEntry[entries.Count];
        Dictionary<ShipId, ShipResourceEntry> lookup = new(entries.Count);
        long totalFuel = 0;
        long totalAmmo = 0;

        for (int i = 0; i < entries.Count; i++)
        {
            ShipResourceEntry entry = entries[i];
            if (entry is null)
            {
                return DomainResult.Failure<ShipResourcesSummary>(
                    "ShipResourcesSummary.NullEntry",
                    "Ships collection cannot contain null entries.");
            }

            if (!lookup.TryAdd(entry.ShipId, entry))
            {
                return DomainResult.Failure<ShipResourcesSummary>(
                    "ShipResourcesSummary.DuplicateShipId",
                    $"Duplicate ShipId '{entry.ShipId}' in ShipResourcesSummary.");
            }

            copy[i] = entry;
            if (entry.FuelBalance is int fuel)
            {
                totalFuel += fuel;
            }

            if (entry.AmmoCount is int ammo)
            {
                totalAmmo += ammo;
            }
        }

        Array.Sort(copy, static (left, right) => left.ShipId.CompareTo(right.ShipId));
        return DomainResult.Success(new ShipResourcesSummary(copy, lookup, totalFuel, totalAmmo));
    }
}
