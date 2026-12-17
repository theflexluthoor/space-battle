using System.Text.Json.Serialization;

using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.Rules.Refueling;

/// <summary>
/// Immutable validated candidate ship evaluated by <see cref="IRefuelingTargetSelector"/> (Flow 4.6, HS-8).
/// </summary>
public sealed record RefuelingTargetCandidate
{
    [JsonConstructor]
    public RefuelingTargetCandidate(
        ShipId shipId,
        FleetId fleetId,
        Vector2D position,
        int fuelBalance,
        int fuelCapacity,
        double distance)
    {
        if (shipId.IsEmpty)
        {
            throw new ArgumentException("ShipId cannot be empty.", nameof(shipId));
        }

        if (fleetId.IsEmpty)
        {
            throw new ArgumentException("FleetId cannot be empty.", nameof(fleetId));
        }

        if (fuelCapacity <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(fuelCapacity),
                fuelCapacity,
                "FuelCapacity must be strictly positive.");
        }

        if (fuelBalance < 0 || fuelBalance > fuelCapacity)
        {
            throw new ArgumentOutOfRangeException(
                nameof(fuelBalance),
                fuelBalance,
                "FuelBalance must be within [0, FuelCapacity].");
        }

        if (!double.IsFinite(distance) || distance < 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(distance),
                distance,
                "Distance must be a finite non-negative number.");
        }

        ShipId = shipId;
        FleetId = fleetId;
        Position = position;
        FuelBalance = fuelBalance;
        FuelCapacity = fuelCapacity;
        Distance = distance;
    }

    public ShipId ShipId { get; }

    public FleetId FleetId { get; }

    public Vector2D Position { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int FuelBalance { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int FuelCapacity { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public double Distance { get; }

    [JsonIgnore]
    public double FuelRatio => (double)FuelBalance / FuelCapacity;
}
