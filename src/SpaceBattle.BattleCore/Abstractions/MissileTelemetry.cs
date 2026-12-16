using System.Text.Json.Serialization;
using SpaceBattle.BattleCore.Catalogs;
using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.BattleCore.Abstractions;

/// <summary>
/// Immutable telemetry projection of a missile exposed to bot decision logic (Context 1 boundary).
/// </summary>
public sealed record MissileTelemetry
{
    [JsonConstructor]
    public MissileTelemetry(
        MissileId id,
        FleetId ownerFleetId,
        ShipId launcherShipId,
        WeaponTypeId weaponTypeId,
        Vector2D position,
        Vector2D velocity,
        bool isActive)
    {
        if (id.IsEmpty)
        {
            throw new ArgumentException("MissileId cannot be empty.", nameof(id));
        }

        if (ownerFleetId.IsEmpty)
        {
            throw new ArgumentException("OwnerFleetId cannot be empty.", nameof(ownerFleetId));
        }

        if (launcherShipId.IsEmpty)
        {
            throw new ArgumentException("LauncherShipId cannot be empty.", nameof(launcherShipId));
        }

        if (weaponTypeId.IsEmpty)
        {
            throw new ArgumentException("WeaponTypeId cannot be empty.", nameof(weaponTypeId));
        }

        Id = id;
        OwnerFleetId = ownerFleetId;
        LauncherShipId = launcherShipId;
        WeaponTypeId = weaponTypeId;
        Position = position;
        Velocity = velocity;
        IsActive = isActive;
    }

    public MissileId Id { get; }

    public FleetId OwnerFleetId { get; }

    public ShipId LauncherShipId { get; }

    public WeaponTypeId WeaponTypeId { get; }

    public Vector2D Position { get; }

    public Vector2D Velocity { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public bool IsActive { get; }
}
