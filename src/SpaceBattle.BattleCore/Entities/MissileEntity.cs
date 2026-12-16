using System.Text.Json.Serialization;
using SpaceBattle.BattleCore.Abstractions;
using SpaceBattle.BattleCore.Catalogs;
using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Entities;

/// <summary>
/// Projectile aggregate launched by a space ship (Flow 3.4).
/// Implements <see cref="IMovable"/> only (never <see cref="IRotatable"/>), preserving strict LSP.
/// </summary>
public sealed class MissileEntity : IMovable
{
    private readonly List<IDomainEvent> _domainEvents = [];
    private readonly TimeProvider _timeProvider;

    private MissileEntity(
        MissileId id,
        FleetId ownerFleetId,
        ShipId launcherShipId,
        WeaponType weaponType,
        Vector2D initialPosition,
        Vector2D velocity,
        TimeProvider timeProvider)
    {
        Id = id;
        OwnerFleetId = ownerFleetId;
        LauncherShipId = launcherShipId;
        WeaponType = weaponType;
        Position = initialPosition;
        Velocity = velocity;
        IsActive = true;
        _timeProvider = timeProvider;
    }

    public MissileId Id { get; }

    public FleetId OwnerFleetId { get; }

    public ShipId LauncherShipId { get; }

    public WeaponType WeaponType { get; }

    public Vector2D Position { get; private set; }

    public Vector2D Velocity { get; }

    public bool IsActive { get; private set; }

    public MissileDeactivationReason? DeactivationReason { get; private set; }

    [JsonIgnore]
    public IReadOnlyList<IDomainEvent> DomainEvents => Array.AsReadOnly(_domainEvents.ToArray());

    public static DomainResult<MissileEntity> Create(
        MissileId id,
        FleetId ownerFleetId,
        ShipId launcherShipId,
        WeaponType weaponType,
        Vector2D initialPosition,
        DiscreteAngle heading,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);

        if (id.IsEmpty)
        {
            return DomainResult.Failure<MissileEntity>("Missile.EmptyId", "Missile identifier cannot be empty.");
        }

        if (ownerFleetId.IsEmpty)
        {
            return DomainResult.Failure<MissileEntity>("Missile.EmptyOwnerFleetId", "Owner fleet identifier cannot be empty.");
        }

        if (launcherShipId.IsEmpty)
        {
            return DomainResult.Failure<MissileEntity>("Missile.EmptyLauncherShipId", "Launcher ship identifier cannot be empty.");
        }

        if (weaponType is null || !weaponType.IsPublished)
        {
            return DomainResult.Failure<MissileEntity>(
                "Missile.UnpublishedWeaponType",
                "Missiles can only be created from a published weapon type.");
        }

        if (!heading.IsInitialized)
        {
            return DomainResult.Failure<MissileEntity>(
                "Missile.InvalidHeading",
                "Missile heading must be an initialized discrete angle.");
        }

        Vector2D velocity = heading.ToVelocityVector(weaponType.MissileSpeed).Value;

        return DomainResult.Success(new MissileEntity(
            id,
            ownerFleetId,
            launcherShipId,
            weaponType,
            initialPosition,
            velocity,
            timeProvider));
    }

    public DomainResult Advance()
    {
        return AdvanceCore(_timeProvider.GetUtcNow());
    }

    public DomainResult Advance(SectorBounds bounds)
    {
        if (!bounds.IsInitialized)
        {
            return DomainResult.Failure("Missile.InvalidSectorBounds", "SectorBounds must be initialized.");
        }

        DateTimeOffset timestamp = _timeProvider.GetUtcNow();
        DomainResult advanceResult = AdvanceCore(timestamp);
        if (advanceResult.IsFailure)
        {
            return advanceResult;
        }

        if (!bounds.Contains(Position))
        {
            DeactivateCore(MissileDeactivationReason.OutOfBounds, timestamp);
        }

        return DomainResult.Success();
    }

    public DomainResult Deactivate(MissileDeactivationReason reason)
    {
        if (!IsActive)
        {
            return DomainResult.Failure("Missile.AlreadyInactive", $"Missile '{Id}' is already inactive.");
        }

        if (!Enum.IsDefined(reason))
        {
            return DomainResult.Failure("Missile.InvalidDeactivationReason", "Unsupported missile deactivation reason.");
        }

        DeactivateCore(reason, _timeProvider.GetUtcNow());
        return DomainResult.Success();
    }

    public MissileTelemetry ToTelemetry()
    {
        return new MissileTelemetry(
            Id,
            OwnerFleetId,
            LauncherShipId,
            WeaponType.Id,
            Position,
            Velocity,
            IsActive);
    }

    public void ClearDomainEvents()
    {
        _domainEvents.Clear();
    }

    DomainResult IMovable.Move()
    {
        return Advance();
    }

    private DomainResult AdvanceCore(DateTimeOffset timestamp)
    {
        if (!IsActive)
        {
            return DomainResult.Failure("Missile.Inactive", $"Missile '{Id}' is inactive and cannot move.");
        }

        Vector2D previous = Position;
        Position = Position.Add(Velocity);

        _domainEvents.Add(new MissileMovedEvent(
            Guid.NewGuid(),
            timestamp,
            Id,
            OwnerFleetId,
            previous,
            Position));

        return DomainResult.Success();
    }

    private void DeactivateCore(MissileDeactivationReason reason, DateTimeOffset timestamp)
    {
        IsActive = false;
        DeactivationReason = reason;

        _domainEvents.Add(new MissileDeactivatedEvent(
            Guid.NewGuid(),
            timestamp,
            Id,
            OwnerFleetId,
            reason,
            Position));
    }
}
