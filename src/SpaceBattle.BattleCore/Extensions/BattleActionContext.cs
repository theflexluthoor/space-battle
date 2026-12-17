using SpaceBattle.BattleCore.Abstractions;
using SpaceBattle.BattleCore.Catalogs;
using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.BattleCore.Extensions;

/// <summary>
/// Context passed to <see cref="IBattleActionInterceptor"/> implementations before and after
/// an atomic ship action executes (Flow 4.1-4.3, 4.7).
/// </summary>
public sealed class BattleActionContext
{
    private readonly Action<IDomainEvent> _eventRecorder;

    public BattleActionContext(
        SessionId sessionId,
        int tickNumber,
        FleetId fleetId,
        ShipId shipId,
        string actionType,
        ShipTelemetry ship,
        DateTimeOffset occurredAtUtc,
        Action<IDomainEvent> eventRecorder,
        RotationDirection? rotationDirection = null,
        int rotationSteps = 0,
        WeaponTypeId? weaponTypeId = null)
    {
        if (sessionId.IsEmpty)
        {
            throw new ArgumentException("SessionId cannot be empty.", nameof(sessionId));
        }

        if (tickNumber < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tickNumber), tickNumber, "TickNumber cannot be negative.");
        }

        if (fleetId.IsEmpty)
        {
            throw new ArgumentException("FleetId cannot be empty.", nameof(fleetId));
        }

        if (shipId.IsEmpty)
        {
            throw new ArgumentException("ShipId cannot be empty.", nameof(shipId));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(actionType);
        ArgumentNullException.ThrowIfNull(ship);
        ArgumentNullException.ThrowIfNull(eventRecorder);

        if (occurredAtUtc == default)
        {
            throw new ArgumentException("OccurredAtUtc cannot be default.", nameof(occurredAtUtc));
        }

        if (rotationDirection is RotationDirection direction && !Enum.IsDefined(direction))
        {
            throw new ArgumentOutOfRangeException(
                nameof(rotationDirection),
                rotationDirection,
                "RotationDirection must be a defined value.");
        }

        if (rotationSteps < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(rotationSteps), rotationSteps, "RotationSteps cannot be negative.");
        }

        if (weaponTypeId is { IsEmpty: true })
        {
            throw new ArgumentException("WeaponTypeId cannot be empty when specified.", nameof(weaponTypeId));
        }

        SessionId = sessionId;
        TickNumber = tickNumber;
        FleetId = fleetId;
        ShipId = shipId;
        ActionType = actionType;
        Ship = ship;
        OccurredAtUtc = occurredAtUtc.ToUniversalTime();
        RotationDirection = rotationDirection;
        RotationSteps = rotationSteps;
        WeaponTypeId = weaponTypeId;
        _eventRecorder = eventRecorder;
    }

    public SessionId SessionId { get; }

    public int TickNumber { get; }

    public FleetId FleetId { get; }

    public ShipId ShipId { get; }

    public string ActionType { get; }

    public ShipTelemetry Ship { get; }

    public DateTimeOffset OccurredAtUtc { get; }

    public RotationDirection? RotationDirection { get; }

    public int RotationSteps { get; }

    public WeaponTypeId? WeaponTypeId { get; }

    public void RecordDomainEvent(IDomainEvent domainEvent)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);
        _eventRecorder(domainEvent);
    }
}
