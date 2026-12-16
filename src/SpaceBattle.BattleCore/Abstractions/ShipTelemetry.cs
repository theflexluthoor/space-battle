using System.Text.Json.Serialization;
using SpaceBattle.BattleCore.Catalogs;
using SpaceBattle.BattleCore.Entities;
using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.BattleCore.Abstractions;

/// <summary>
/// Immutable telemetry projection of a space ship exposed to bot decision logic (Context 1 boundary).
/// </summary>
public sealed record ShipTelemetry
{
    [JsonConstructor]
    public ShipTelemetry(
        ShipId id,
        FleetId fleetId,
        ShipClassId shipClassId,
        Vector2D position,
        DiscreteAngle heading,
        double speed,
        HitPoints shield,
        HitPoints hull,
        ShipStatus status)
    {
        if (id.IsEmpty)
        {
            throw new ArgumentException("ShipId cannot be empty.", nameof(id));
        }

        if (fleetId.IsEmpty)
        {
            throw new ArgumentException("FleetId cannot be empty.", nameof(fleetId));
        }

        if (shipClassId.IsEmpty)
        {
            throw new ArgumentException("ShipClassId cannot be empty.", nameof(shipClassId));
        }

        if (!heading.IsInitialized)
        {
            throw new ArgumentException("Heading must be initialized.", nameof(heading));
        }

        if (!double.IsFinite(speed) || speed < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(speed), speed, "Speed must be a finite non-negative number.");
        }

        if (!Enum.IsDefined(status))
        {
            throw new ArgumentOutOfRangeException(nameof(status), status, "ShipStatus must be a defined value.");
        }

        Id = id;
        FleetId = fleetId;
        ShipClassId = shipClassId;
        Position = position;
        Heading = heading;
        Speed = speed;
        Shield = shield;
        Hull = hull;
        Status = status;
    }

    public ShipId Id { get; }

    public FleetId FleetId { get; }

    public ShipClassId ShipClassId { get; }

    public Vector2D Position { get; }

    public DiscreteAngle Heading { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public double Speed { get; }

    public HitPoints Shield { get; }

    public HitPoints Hull { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public ShipStatus Status { get; }
}
