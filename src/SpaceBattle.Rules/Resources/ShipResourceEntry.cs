using System.Text.Json.Serialization;

using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.Rules.Resources;

/// <summary>
/// Immutable per-ship fuel and missile ammunition telemetry projection (Read Model).
/// </summary>
public sealed record ShipResourceEntry
{
    [JsonConstructor]
    public ShipResourceEntry(
        ShipId shipId,
        int? fuelBalance,
        int? fuelCapacity,
        int? ammoCount,
        int? ammoCapacity)
    {
        if (shipId.IsEmpty)
        {
            throw new ArgumentException("ShipId cannot be empty.", nameof(shipId));
        }

        ValidateResourcePair(fuelBalance, fuelCapacity, nameof(fuelBalance), nameof(fuelCapacity));
        ValidateResourcePair(ammoCount, ammoCapacity, nameof(ammoCount), nameof(ammoCapacity));

        ShipId = shipId;
        FuelBalance = fuelBalance;
        FuelCapacity = fuelCapacity;
        AmmoCount = ammoCount;
        AmmoCapacity = ammoCapacity;
    }

    public ShipId ShipId { get; }

    public int? FuelBalance { get; }

    public int? FuelCapacity { get; }

    public int? AmmoCount { get; }

    public int? AmmoCapacity { get; }

    private static void ValidateResourcePair(
        int? current,
        int? capacity,
        string currentParamName,
        string capacityParamName)
    {
        if (current.HasValue != capacity.HasValue)
        {
            throw new ArgumentException(
                $"{currentParamName} and {capacityParamName} must either both be specified or both be null.",
                currentParamName);
        }

        if (current is int value)
        {
            int cap = capacity!.Value;
            if (cap < 0)
            {
                throw new ArgumentOutOfRangeException(capacityParamName, cap, $"{capacityParamName} cannot be negative.");
            }

            if (value < 0 || value > cap)
            {
                throw new ArgumentOutOfRangeException(
                    currentParamName,
                    value,
                    $"{currentParamName} must lie within [0, {cap}].");
            }
        }
    }
}
