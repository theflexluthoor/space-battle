using System.Collections.Concurrent;

using SpaceBattle.BattleCore.Abstractions;
using SpaceBattle.BattleCore.Catalogs;
using SpaceBattle.BattleCore.Commands;
using SpaceBattle.BattleCore.Entities;
using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.App.Bots;

/// <summary>
/// Shared tactical geometry helpers for deterministic AI bot implementations (no random drift).
/// </summary>
internal static class BotNavigationHelper
{
    public static ShipTelemetry? FindNearestEnemy(ShipTelemetry ship, IReadOnlyList<ShipTelemetry> visibleEnemies)
    {
        ShipTelemetry? nearest = null;
        double bestDistanceSquared = double.PositiveInfinity;

        for (int index = 0; index < visibleEnemies.Count; index++)
        {
            ShipTelemetry candidate = visibleEnemies[index];
            if (candidate.Status != ShipStatus.Alive)
            {
                continue;
            }

            double dx = candidate.Position.X - ship.Position.X;
            double dy = candidate.Position.Y - ship.Position.Y;
            double distSq = (dx * dx) + (dy * dy);
            if (distSq < bestDistanceSquared)
            {
                bestDistanceSquared = distSq;
                nearest = candidate;
            }
        }

        return nearest;
    }

    public static int ComputeTargetDirection(Vector2D from, Vector2D to, int directionsNumber)
    {
        double angle = Math.Atan2(to.Y - from.Y, to.X - from.X);
        if (angle < 0.0)
        {
            angle += 2.0 * Math.PI;
        }

        double sectorAngle = (2.0 * Math.PI) / directionsNumber;
        int rawDirection = (int)Math.Round(angle / sectorAngle, MidpointRounding.AwayFromZero);
        return ((rawDirection % directionsNumber) + directionsNumber) % directionsNumber;
    }

    public static int ComputeSignedTurnDelta(int currentDirection, int targetDirection, int directionsNumber)
    {
        int ccw = (((targetDirection - currentDirection) % directionsNumber) + directionsNumber) % directionsNumber;
        int cw = directionsNumber - ccw;
        return ccw <= cw ? ccw : -cw;
    }

    public static bool IsNearBoundary(Vector2D position, SectorBounds bounds, double margin)
    {
        return position.X <= bounds.MinX + margin
            || position.X >= bounds.MaxX - margin
            || position.Y <= bounds.MinY + margin
            || position.Y >= bounds.MaxY - margin;
    }

    public static IBattleCommand CreateTurnCommand(ShipId shipId, int signedDelta)
    {
        RotationDirection direction = signedDelta >= 0
            ? RotationDirection.CounterClockwise
            : RotationDirection.Clockwise;
        return RotateShipCommand.Create(shipId, direction, steps: 1).Value;
    }

    public static IBattleCommand ComposeForShip(ShipId shipId, List<IBattleCommand> actions)
    {
        if (actions.Count == 0)
        {
            return NullBattleCommand.Create(shipId).Value;
        }

        if (actions.Count == 1)
        {
            return actions[0];
        }

        return MacroBattleCommand.Create(shipId, actions).Value;
    }
}

/// <summary>
/// Aggressive pursuit bot closing distance to the nearest enemy and firing when aligned (Strategy + LSP).
/// </summary>
public sealed class HunterBot : IBotCommandSource
{
    private readonly WeaponTypeId _weaponTypeId;
    private readonly double _fireRange;

    public HunterBot(WeaponTypeId weaponTypeId, double fireRange = 75.0)
    {
        if (weaponTypeId.IsEmpty)
        {
            throw new ArgumentException("WeaponTypeId cannot be empty.", nameof(weaponTypeId));
        }

        _weaponTypeId = weaponTypeId;
        _fireRange = fireRange;
    }

    public IReadOnlyList<IBattleCommand> GetCommands(BotDecisionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        List<IBattleCommand> commands = new(context.FriendlyShips.Count);

        for (int index = 0; index < context.FriendlyShips.Count; index++)
        {
            ShipTelemetry ship = context.FriendlyShips[index];
            if (ship.Status != ShipStatus.Alive)
            {
                continue;
            }

            ShipTelemetry? enemy = BotNavigationHelper.FindNearestEnemy(ship, context.VisibleEnemyShips);
            if (enemy is null)
            {
                Vector2D center = Vector2D.Create(
                    (context.SectorBounds.MinX + context.SectorBounds.MaxX) / 2.0,
                    (context.SectorBounds.MinY + context.SectorBounds.MaxY) / 2.0).Value;
                int centerDir = BotNavigationHelper.ComputeTargetDirection(ship.Position, center, ship.Heading.DirectionsNumber);
                int centerDelta = BotNavigationHelper.ComputeSignedTurnDelta(ship.Heading.Direction, centerDir, ship.Heading.DirectionsNumber);
                commands.Add(centerDelta != 0
                    ? BotNavigationHelper.CreateTurnCommand(ship.Id, centerDelta)
                    : MoveShipCommand.Create(ship.Id).Value);
                continue;
            }

            int targetDir = BotNavigationHelper.ComputeTargetDirection(ship.Position, enemy.Position, ship.Heading.DirectionsNumber);
            int delta = BotNavigationHelper.ComputeSignedTurnDelta(ship.Heading.Direction, targetDir, ship.Heading.DirectionsNumber);
            double distance = ship.Position.DistanceTo(enemy.Position);

            if (delta != 0)
            {
                commands.Add(BotNavigationHelper.CreateTurnCommand(ship.Id, delta));
            }
            else if (distance <= _fireRange && context.TickNumber % 2 == 0)
            {
                commands.Add(LaunchMissileCommand.Create(ship.Id, _weaponTypeId).Value);
            }
            else if (distance > 14.0)
            {
                commands.Add(MoveShipCommand.Create(ship.Id).Value);
            }
            else
            {
                commands.Add(LaunchMissileCommand.Create(ship.Id, _weaponTypeId).Value);
            }
        }

        return Array.AsReadOnly(commands.ToArray());
    }
}

/// <summary>
/// Evasive standoff bot maintaining medium range, turning away when pressed, and firing opportunistic salvos.
/// </summary>
public sealed class KiterBot : IBotCommandSource
{
    private readonly WeaponTypeId _weaponTypeId;
    private readonly double _preferredMinRange;

    public KiterBot(WeaponTypeId weaponTypeId, double preferredMinRange = 28.0)
    {
        if (weaponTypeId.IsEmpty)
        {
            throw new ArgumentException("WeaponTypeId cannot be empty.", nameof(weaponTypeId));
        }

        _weaponTypeId = weaponTypeId;
        _preferredMinRange = preferredMinRange;
    }

    public IReadOnlyList<IBattleCommand> GetCommands(BotDecisionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        List<IBattleCommand> commands = new(context.FriendlyShips.Count);

        for (int index = 0; index < context.FriendlyShips.Count; index++)
        {
            ShipTelemetry ship = context.FriendlyShips[index];
            if (ship.Status != ShipStatus.Alive)
            {
                continue;
            }

            ShipTelemetry? enemy = BotNavigationHelper.FindNearestEnemy(ship, context.VisibleEnemyShips);
            if (enemy is null)
            {
                commands.Add(MoveShipCommand.Create(ship.Id).Value);
                continue;
            }

            double distance = ship.Position.DistanceTo(enemy.Position);
            int enemyDir = BotNavigationHelper.ComputeTargetDirection(ship.Position, enemy.Position, ship.Heading.DirectionsNumber);
            int aimDelta = BotNavigationHelper.ComputeSignedTurnDelta(ship.Heading.Direction, enemyDir, ship.Heading.DirectionsNumber);

            if (aimDelta == 0 && context.TickNumber % 3 == 0)
            {
                commands.Add(LaunchMissileCommand.Create(ship.Id, _weaponTypeId).Value);
                continue;
            }

            if (distance < _preferredMinRange && !BotNavigationHelper.IsNearBoundary(ship.Position, context.SectorBounds, margin: 12.0))
            {
                int evadeDir = (enemyDir + (ship.Heading.DirectionsNumber / 2)) % ship.Heading.DirectionsNumber;
                int evadeDelta = BotNavigationHelper.ComputeSignedTurnDelta(ship.Heading.Direction, evadeDir, ship.Heading.DirectionsNumber);
                commands.Add(evadeDelta != 0
                    ? BotNavigationHelper.CreateTurnCommand(ship.Id, evadeDelta)
                    : MoveShipCommand.Create(ship.Id).Value);
                continue;
            }

            if (aimDelta != 0)
            {
                commands.Add(BotNavigationHelper.CreateTurnCommand(ship.Id, aimDelta));
            }
            else if (context.TickNumber % 2 == 1)
            {
                commands.Add(LaunchMissileCommand.Create(ship.Id, _weaponTypeId).Value);
            }
            else
            {
                commands.Add(MoveShipCommand.Create(ship.Id).Value);
            }
        }

        return Array.AsReadOnly(commands.ToArray());
    }
}

/// <summary>
/// Fuel-conserving precision bot prioritizing discrete heading alignment and steady missile volleys.
/// </summary>
public sealed class SniperBot : IBotCommandSource
{
    private readonly WeaponTypeId _weaponTypeId;

    public SniperBot(WeaponTypeId weaponTypeId)
    {
        if (weaponTypeId.IsEmpty)
        {
            throw new ArgumentException("WeaponTypeId cannot be empty.", nameof(weaponTypeId));
        }

        _weaponTypeId = weaponTypeId;
    }

    public IReadOnlyList<IBattleCommand> GetCommands(BotDecisionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        List<IBattleCommand> commands = new(context.FriendlyShips.Count);

        for (int index = 0; index < context.FriendlyShips.Count; index++)
        {
            ShipTelemetry ship = context.FriendlyShips[index];
            if (ship.Status != ShipStatus.Alive)
            {
                continue;
            }

            ShipTelemetry? enemy = BotNavigationHelper.FindNearestEnemy(ship, context.VisibleEnemyShips);
            if (enemy is null)
            {
                commands.Add(NullBattleCommand.Create(ship.Id).Value);
                continue;
            }

            int targetDir = BotNavigationHelper.ComputeTargetDirection(ship.Position, enemy.Position, ship.Heading.DirectionsNumber);
            int delta = BotNavigationHelper.ComputeSignedTurnDelta(ship.Heading.Direction, targetDir, ship.Heading.DirectionsNumber);

            if (delta != 0)
            {
                commands.Add(BotNavigationHelper.CreateTurnCommand(ship.Id, delta));
            }
            else if (context.TickNumber % 2 == 0)
            {
                commands.Add(LaunchMissileCommand.Create(ship.Id, _weaponTypeId).Value);
            }
            else
            {
                commands.Add(NullBattleCommand.Create(ship.Id).Value);
            }
        }

        return Array.AsReadOnly(commands.ToArray());
    }
}

/// <summary>
/// Agile real-time dogfight AI using <see cref="MacroBattleCommand"/> to curve, strafe, avoid borders,
/// and fire on the move without stopping to turn (Strategy + Composite Command).
/// </summary>
public sealed class ArenaAceBot : IBotCommandSource
{
    private readonly WeaponTypeId _weaponTypeId;
    private readonly int _fireIntervalTicks;
    private readonly Dictionary<ShipId, int> _nextFireTickByShip = [];

    public ArenaAceBot(WeaponTypeId weaponTypeId, int weaponCooldownTicks = 2)
    {
        if (weaponTypeId.IsEmpty)
        {
            throw new ArgumentException("WeaponTypeId cannot be empty.", nameof(weaponTypeId));
        }

        _weaponTypeId = weaponTypeId;
        _fireIntervalTicks = Math.Max(4, (weaponCooldownTicks * 2) + 2);
    }

    public IReadOnlyList<IBattleCommand> GetCommands(BotDecisionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        List<IBattleCommand> commands = new(context.FriendlyShips.Count);

        Vector2D arenaCenter = Vector2D.Create(
            (context.SectorBounds.MinX + context.SectorBounds.MaxX) / 2.0,
            (context.SectorBounds.MinY + context.SectorBounds.MaxY) / 2.0).Value;

        for (int index = 0; index < context.FriendlyShips.Count; index++)
        {
            ShipTelemetry ship = context.FriendlyShips[index];
            if (ship.Status != ShipStatus.Alive)
            {
                continue;
            }

            ShipTelemetry? enemy = BotNavigationHelper.FindNearestEnemy(ship, context.VisibleEnemyShips);
            int dirs = ship.Heading.DirectionsNumber;
            List<IBattleCommand> shipActions = new(3);

            if (enemy is null)
            {
                int centerDir = BotNavigationHelper.ComputeTargetDirection(ship.Position, arenaCenter, dirs);
                int delta = BotNavigationHelper.ComputeSignedTurnDelta(ship.Heading.Direction, centerDir, dirs);
                if (delta != 0)
                {
                    shipActions.Add(BotNavigationHelper.CreateTurnCommand(ship.Id, delta));
                }

                shipActions.Add(MoveShipCommand.Create(ship.Id).Value);
                commands.Add(BotNavigationHelper.ComposeForShip(ship.Id, shipActions));
                continue;
            }

            double distance = ship.Position.DistanceTo(enemy.Position);
            int enemyDir = BotNavigationHelper.ComputeTargetDirection(ship.Position, enemy.Position, dirs);
            int aimDelta = BotNavigationHelper.ComputeSignedTurnDelta(ship.Heading.Direction, enemyDir, dirs);

            // Steer smoothly back toward center if too close to an edge; otherwise orbit or pursue enemy.
            double borderMargin = Math.Max(11.0, Math.Min(context.SectorBounds.Width, context.SectorBounds.Height) * 0.16);
            double flankRange = Math.Max(22.0, context.SectorBounds.Height * 0.34);
            double engageFireRange = Math.Max(72.0, context.SectorBounds.Width * 0.72);
            int desiredDir;
            if (BotNavigationHelper.IsNearBoundary(ship.Position, context.SectorBounds, margin: borderMargin))
            {
                desiredDir = BotNavigationHelper.ComputeTargetDirection(ship.Position, arenaCenter, dirs);
            }
            else if (distance < flankRange)
            {
                // Flank / circle smoothly around player at close range
                desiredDir = (enemyDir + (dirs / 4)) % dirs;
            }
            else
            {
                desiredDir = enemyDir;
            }

            int steerDelta = BotNavigationHelper.ComputeSignedTurnDelta(ship.Heading.Direction, desiredDir, dirs);
            if (steerDelta != 0)
            {
                shipActions.Add(BotNavigationHelper.CreateTurnCommand(ship.Id, steerDelta));
            }

            // Continuous flight: keep cruising unless directly face-to-face at point-blank range
            int aimTolerance = Math.Max(1, dirs / 24);
            if (distance > 14.0 || Math.Abs(aimDelta) > aimTolerance)
            {
                shipActions.Add(MoveShipCommand.Create(ship.Id).Value);
            }

            if (shipActions.Count > 0)
            {
                commands.Add(BotNavigationHelper.ComposeForShip(ship.Id, shipActions));
            }

            // Opportunistic firing on the move as an independent command so border/fuel blocks never suppress volleys
            int readyTick = _nextFireTickByShip.GetValueOrDefault(ship.Id, 0);
            if (Math.Abs(aimDelta) <= aimTolerance && distance <= engageFireRange && context.TickNumber >= readyTick)
            {
                commands.Add(LaunchMissileCommand.Create(ship.Id, _weaponTypeId).Value);
                _nextFireTickByShip[ship.Id] = context.TickNumber + _fireIntervalTicks;
            }
            else if (shipActions.Count == 0)
            {
                commands.Add(NullBattleCommand.Create(ship.Id).Value);
            }
        }

        return Array.AsReadOnly(commands.ToArray());
    }
}

/// <summary>
/// Immutable live controller state submitted by a human player in real-time mode (no polling spam).
/// </summary>
public readonly record struct RealTimePilotIntent(
    bool Thrust,
    bool TurnLeft,
    bool TurnRight,
    bool Fire);

/// <summary>
/// Thread-safe real-time pilot adapter combining simultaneous turn + thrust + fire inputs into
/// <see cref="MacroBattleCommand"/> on every simulation tick while respecting weapon cooldowns (Adapter + LSP).
/// </summary>
/// <summary>
/// Deterministic idle fallback <see cref="IBotCommandSource"/> emitting no-op commands when no external
/// user commands were queued through <c>BattleEndpointGateway</c> for the current tick.
/// </summary>
public sealed class IdleBotCommandSource : IBotCommandSource
{
    public IReadOnlyList<IBattleCommand> GetCommands(BotDecisionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        List<IBattleCommand> commands = new(context.FriendlyShips.Count);
        for (int index = 0; index < context.FriendlyShips.Count; index++)
        {
            ShipTelemetry ship = context.FriendlyShips[index];
            if (ship.Status == ShipStatus.Alive)
            {
                commands.Add(NullBattleCommand.Create(ship.Id).Value);
            }
        }

        return Array.AsReadOnly(commands.ToArray());
    }
}

/// <summary>
/// Thread-safe lock-free real-time pilot state combining held keys/buttons (W/A/D/Space) with
/// rising-edge one-shot latches so short taps never drop and commands can be submitted via
/// <c>BattleEndpointGateway</c> or consumed directly as an <see cref="IBotCommandSource"/>.
/// </summary>
public sealed class RealTimePilotCommandSource : IBotCommandSource
{
    private readonly Lock _sequenceLock = new();
    private WeaponTypeId _weaponTypeId;
    private int _weaponCooldownTicks;
    private string _lastClientId = string.Empty;
    private long _lastSequence;
    private int _packedIntent;
    private int _oneShotFirePending;
    private int _oneShotTurnDelta;
    private int _oneShotThrustPending;
    private int _nextWeaponReadyTick;

    public RealTimePilotCommandSource(WeaponTypeId weaponTypeId, int weaponCooldownTicks = 2)
    {
        if (weaponTypeId.IsEmpty)
        {
            throw new ArgumentException("WeaponTypeId cannot be empty.", nameof(weaponTypeId));
        }

        _weaponTypeId = weaponTypeId;
        _weaponCooldownTicks = Math.Max(0, weaponCooldownTicks);
    }

    public int NextWeaponReadyTick => Volatile.Read(ref _nextWeaponReadyTick);

    public int WeaponCooldownInterval
    {
        get
        {
            lock (_sequenceLock)
            {
                return _weaponCooldownTicks + 1;
            }
        }
    }

    public WeaponTypeId ActiveWeaponTypeId
    {
        get
        {
            lock (_sequenceLock)
            {
                return _weaponTypeId;
            }
        }
    }

    public void SetActiveWeapon(WeaponTypeId weaponTypeId, int weaponCooldownTicks)
    {
        if (weaponTypeId.IsEmpty)
        {
            throw new ArgumentException("WeaponTypeId cannot be empty.", nameof(weaponTypeId));
        }

        lock (_sequenceLock)
        {
            _weaponTypeId = weaponTypeId;
            _weaponCooldownTicks = Math.Max(0, weaponCooldownTicks);
        }
    }

    /// <summary>
    /// Orders concurrent HTTP input updates per client without blocking on the battle session lock,
    /// discarding stale out-of-order packets so rapid key taps never stick controls.
    /// </summary>
    public bool TryUpdateSequencedIntent(string clientId, long? sequence, RealTimePilotIntent intent)
    {
        if (sequence.HasValue)
        {
            string normalizedClient = clientId ?? string.Empty;
            lock (_sequenceLock)
            {
                if (!string.Equals(normalizedClient, _lastClientId, StringComparison.Ordinal))
                {
                    _lastClientId = normalizedClient;
                    _lastSequence = sequence.Value;
                }
                else if (sequence.Value <= _lastSequence)
                {
                    return false;
                }
                else
                {
                    _lastSequence = sequence.Value;
                }

                UpdateHeldIntent(intent);
                return true;
            }
        }

        lock (_sequenceLock)
        {
            UpdateHeldIntent(intent);
        }

        return true;
    }

    public void UpdateHeldIntent(RealTimePilotIntent intent)
    {
        int bits = (intent.Thrust ? 1 : 0)
            | (intent.TurnLeft ? 2 : 0)
            | (intent.TurnRight ? 4 : 0)
            | (intent.Fire ? 8 : 0);
        int previous = Interlocked.Exchange(ref _packedIntent, bits);

        // Latch rising edges so crisp short key taps (< 100 ms) between server ticks are never swallowed.
        if ((previous & 1) == 0 && intent.Thrust)
        {
            TriggerOneShotMove();
        }

        if ((previous & 2) == 0 && intent.TurnLeft && !intent.TurnRight)
        {
            TriggerOneShotTurn(+1);
        }
        else if ((previous & 4) == 0 && intent.TurnRight && !intent.TurnLeft)
        {
            TriggerOneShotTurn(-1);
        }

        if ((previous & 8) == 0 && intent.Fire)
        {
            TriggerOneShotFire();
        }
    }

    public void TriggerOneShotMove()
    {
        _ = Interlocked.Exchange(ref _oneShotThrustPending, 1);
    }

    public void TriggerOneShotTurn(int signedDelta)
    {
        _ = Interlocked.Exchange(ref _oneShotTurnDelta, signedDelta >= 0 ? 1 : -1);
    }

    public void TriggerOneShotFire()
    {
        _ = Interlocked.Exchange(ref _oneShotFirePending, 1);
    }

    public void Reset()
    {
        lock (_sequenceLock)
        {
            _lastClientId = string.Empty;
            _lastSequence = 0;
            Volatile.Write(ref _packedIntent, 0);
            _ = Interlocked.Exchange(ref _oneShotFirePending, 0);
            _ = Interlocked.Exchange(ref _oneShotTurnDelta, 0);
            _ = Interlocked.Exchange(ref _oneShotThrustPending, 0);
            Volatile.Write(ref _nextWeaponReadyTick, 0);
        }
    }

    public IReadOnlyList<IBattleCommand> ConsumeIntentCommandsForTick(
        IReadOnlyList<ShipTelemetry> friendlyShips,
        int tickNumber,
        bool includeIdleHold = false,
        bool flagshipOnly = false)
    {
        ArgumentNullException.ThrowIfNull(friendlyShips);

        WeaponTypeId activeWeapon;
        int weaponCooldown;
        lock (_sequenceLock)
        {
            activeWeapon = _weaponTypeId;
            weaponCooldown = _weaponCooldownTicks;
        }

        int bits = Volatile.Read(ref _packedIntent);
        // Drain one-shot latches unconditionally before combining with held bits so releasing a held key never fires a phantom tick.
        bool oneShotThrust = Interlocked.Exchange(ref _oneShotThrustPending, 0) != 0;
        bool oneShotFire = Interlocked.Exchange(ref _oneShotFirePending, 0) != 0;
        int oneShotTurn = Interlocked.Exchange(ref _oneShotTurnDelta, 0);

        bool thrust = (bits & 1) != 0 || oneShotThrust;
        bool turnLeft = (bits & 2) != 0;
        bool turnRight = (bits & 4) != 0;
        bool fireRequested = (bits & 8) != 0 || oneShotFire;

        int turnDelta = 0;
        if (turnLeft && !turnRight)
        {
            turnDelta = 1;
        }
        else if (turnRight && !turnLeft)
        {
            turnDelta = -1;
        }
        else if (oneShotTurn != 0)
        {
            turnDelta = oneShotTurn;
        }

        int readyTick = Volatile.Read(ref _nextWeaponReadyTick);
        bool canFireNow = fireRequested && tickNumber >= readyTick;
        bool firedAny = false;

        int limit = flagshipOnly ? Math.Min(1, friendlyShips.Count) : friendlyShips.Count;
        List<IBattleCommand> commands = new(limit);
        for (int index = 0; index < limit; index++)
        {
            ShipTelemetry ship = friendlyShips[index];
            if (ship.Status != ShipStatus.Alive)
            {
                continue;
            }

            List<IBattleCommand> moveActions = new(2);
            if (turnDelta != 0)
            {
                moveActions.Add(BotNavigationHelper.CreateTurnCommand(ship.Id, turnDelta));
            }

            if (thrust)
            {
                moveActions.Add(MoveShipCommand.Create(ship.Id).Value);
            }

            if (moveActions.Count > 0)
            {
                commands.Add(BotNavigationHelper.ComposeForShip(ship.Id, moveActions));
            }

            // Issue fire independently after movement macro so wall/fuel move rejections never cancel firing.
            if (canFireNow)
            {
                commands.Add(LaunchMissileCommand.Create(ship.Id, activeWeapon).Value);
                firedAny = true;
            }
            else if (includeIdleHold && moveActions.Count == 0)
            {
                commands.Add(NullBattleCommand.Create(ship.Id).Value);
            }
        }

        if (firedAny)
        {
            Volatile.Write(ref _nextWeaponReadyTick, tickNumber + weaponCooldown + 1);
        }

        return Array.AsReadOnly(commands.ToArray());
    }

    public IReadOnlyList<IBattleCommand> GetCommands(BotDecisionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return ConsumeIntentCommandsForTick(context.FriendlyShips, context.TickNumber, includeIdleHold: true);
    }
}

/// <summary>
/// Interactive command-queue <see cref="IBotCommandSource"/> adapter enabling turn-by-turn human control
/// while maintaining full LSP substitutability with AI bots.
/// </summary>
public sealed class InteractiveCommandQueueBot : IBotCommandSource
{
    private const int MaxPendingActions = 4;

    private readonly ConcurrentQueue<Func<ShipId, WeaponTypeId, IBattleCommand>> _pendingActions = new();
    private readonly WeaponTypeId _defaultWeaponTypeId;
    private readonly IBotCommandSource? _idleFallback;

    public InteractiveCommandQueueBot(WeaponTypeId defaultWeaponTypeId, IBotCommandSource? idleFallback = null)
    {
        if (defaultWeaponTypeId.IsEmpty)
        {
            throw new ArgumentException("DefaultWeaponTypeId cannot be empty.", nameof(defaultWeaponTypeId));
        }

        _defaultWeaponTypeId = defaultWeaponTypeId;
        _idleFallback = idleFallback;
    }

    public int PendingCount => _pendingActions.Count;

    public void EnqueueMove()
    {
        EnqueueBounded(static (shipId, _) => MoveShipCommand.Create(shipId).Value);
    }

    public void EnqueueRotateCounterClockwise()
    {
        EnqueueBounded(static (shipId, _) => RotateShipCommand.Create(shipId, RotationDirection.CounterClockwise, steps: 1).Value);
    }

    public void EnqueueRotateClockwise()
    {
        EnqueueBounded(static (shipId, _) => RotateShipCommand.Create(shipId, RotationDirection.Clockwise, steps: 1).Value);
    }

    public void EnqueueFire()
    {
        EnqueueBounded(static (shipId, weaponId) => LaunchMissileCommand.Create(shipId, weaponId).Value);
    }

    public void EnqueueHold()
    {
        EnqueueBounded(static (shipId, _) => NullBattleCommand.Create(shipId).Value);
    }

    public IReadOnlyList<IBattleCommand> GetCommands(BotDecisionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (_pendingActions.TryDequeue(out Func<ShipId, WeaponTypeId, IBattleCommand>? actionFactory))
        {
            List<IBattleCommand> issued = new(context.FriendlyShips.Count);
            for (int index = 0; index < context.FriendlyShips.Count; index++)
            {
                ShipTelemetry ship = context.FriendlyShips[index];
                if (ship.Status == ShipStatus.Alive)
                {
                    issued.Add(actionFactory(ship.Id, _defaultWeaponTypeId));
                }
            }

            return Array.AsReadOnly(issued.ToArray());
        }

        if (_idleFallback is not null)
        {
            return _idleFallback.GetCommands(context);
        }

        List<IBattleCommand> holdCommands = new(context.FriendlyShips.Count);
        for (int index = 0; index < context.FriendlyShips.Count; index++)
        {
            ShipTelemetry ship = context.FriendlyShips[index];
            if (ship.Status == ShipStatus.Alive)
            {
                holdCommands.Add(NullBattleCommand.Create(ship.Id).Value);
            }
        }

        return Array.AsReadOnly(holdCommands.ToArray());
    }

    private void EnqueueBounded(Func<ShipId, WeaponTypeId, IBattleCommand> action)
    {
        if (_pendingActions.Count >= MaxPendingActions)
        {
            _ = _pendingActions.TryDequeue(out _);
        }

        _pendingActions.Enqueue(action);
    }
}

/// <summary>
/// Console keyboard adapter translating keystrokes (EN and RU layouts) into queued domain commands (Adapter + LSP).
/// </summary>
public sealed class KeyboardBotCommandSource : IBotCommandSource
{
    private readonly InteractiveCommandQueueBot _queueBot;
    private readonly Dictionary<ConsoleKey, Action> _keyBindings;
    private readonly Dictionary<char, Action> _charBindings;

    public KeyboardBotCommandSource(WeaponTypeId defaultWeaponTypeId)
    {
        _queueBot = new InteractiveCommandQueueBot(defaultWeaponTypeId);
        _keyBindings = new Dictionary<ConsoleKey, Action>
        {
            [ConsoleKey.W] = _queueBot.EnqueueMove,
            [ConsoleKey.UpArrow] = _queueBot.EnqueueMove,
            [ConsoleKey.A] = _queueBot.EnqueueRotateCounterClockwise,
            [ConsoleKey.LeftArrow] = _queueBot.EnqueueRotateCounterClockwise,
            [ConsoleKey.D] = _queueBot.EnqueueRotateClockwise,
            [ConsoleKey.RightArrow] = _queueBot.EnqueueRotateClockwise,
            [ConsoleKey.F] = _queueBot.EnqueueFire,
            [ConsoleKey.Spacebar] = _queueBot.EnqueueFire,
            [ConsoleKey.S] = _queueBot.EnqueueHold,
            [ConsoleKey.DownArrow] = _queueBot.EnqueueHold,
        };

        _charBindings = new Dictionary<char, Action>
        {
            ['w'] = _queueBot.EnqueueMove,
            ['ц'] = _queueBot.EnqueueMove,
            ['a'] = _queueBot.EnqueueRotateCounterClockwise,
            ['ф'] = _queueBot.EnqueueRotateCounterClockwise,
            ['d'] = _queueBot.EnqueueRotateClockwise,
            ['в'] = _queueBot.EnqueueRotateClockwise,
            ['f'] = _queueBot.EnqueueFire,
            ['а'] = _queueBot.EnqueueFire,
            [' '] = _queueBot.EnqueueFire,
            ['s'] = _queueBot.EnqueueHold,
            ['ы'] = _queueBot.EnqueueHold,
        };
    }

    public bool TryHandleKey(ConsoleKey key)
    {
        if (_keyBindings.TryGetValue(key, out Action? handler))
        {
            handler();
            return true;
        }

        return false;
    }

    public bool TryHandleKey(ConsoleKeyInfo keyInfo)
    {
        if (_keyBindings.TryGetValue(keyInfo.Key, out Action? keyHandler))
        {
            keyHandler();
            return true;
        }

        char ch = char.ToLowerInvariant(keyInfo.KeyChar);
        if (_charBindings.TryGetValue(ch, out Action? charHandler))
        {
            charHandler();
            return true;
        }

        return false;
    }

    public IReadOnlyList<IBattleCommand> GetCommands(BotDecisionContext context)
    {
        return _queueBot.GetCommands(context);
    }
}
