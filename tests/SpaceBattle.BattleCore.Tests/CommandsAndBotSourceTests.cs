using System.Text.Json;
using SpaceBattle.BattleCore.Abstractions;
using SpaceBattle.BattleCore.Catalogs;
using SpaceBattle.BattleCore.Commands;
using SpaceBattle.BattleCore.Entities;
using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Tests;

public sealed class CommandsAndBotSourceTests
{
    [Fact]
    public void AtomicCommands_ShouldValidateAndDispatchPolymorphically()
    {
        ShipId shipId = ShipId.New();
        WeaponTypeId weaponId = WeaponTypeId.Create("torpedo");
        RecordingCommandContext context = new();

        Assert.Equal("Command.EmptyShipId", MoveShipCommand.Create(default).Error!.Code);
        Assert.Equal("Command.EmptyShipId", RotateShipCommand.Create(default, RotationDirection.Clockwise).Error!.Code);
        Assert.Equal("Command.InvalidRotationDirection", RotateShipCommand.Create(shipId, (RotationDirection)99).Error!.Code);
        Assert.Equal("Command.InvalidRotationSteps", RotateShipCommand.Create(shipId, RotationDirection.Clockwise, 0).Error!.Code);
        Assert.Equal("Command.InvalidRotationSteps", RotateShipCommand.Create(shipId, RotationDirection.Clockwise, -1).Error!.Code);
        Assert.Equal("Command.EmptyShipId", LaunchMissileCommand.Create(default, weaponId).Error!.Code);
        Assert.Equal("Command.EmptyWeaponTypeId", LaunchMissileCommand.Create(shipId, default).Error!.Code);
        Assert.Equal("Command.EmptyShipId", NullBattleCommand.Create(default).Error!.Code);

        MoveShipCommand move = MoveShipCommand.Create(shipId).Value;
        RotateShipCommand rotate = RotateShipCommand.Create(shipId, RotationDirection.CounterClockwise, 2).Value;
        LaunchMissileCommand launch = LaunchMissileCommand.Create(shipId, weaponId).Value;
        NullBattleCommand noop = NullBattleCommand.Create(shipId).Value;

        Assert.Equal(MoveShipCommand.CanonicalType, move.CommandType);
        Assert.Equal(RotateShipCommand.CanonicalType, rotate.CommandType);
        Assert.Equal(LaunchMissileCommand.CanonicalType, launch.CommandType);
        Assert.Equal(NullBattleCommand.CanonicalType, noop.CommandType);
        Assert.Equal(shipId, noop.ShipId);
        Assert.Equal(RotationDirection.CounterClockwise, rotate.Direction);
        Assert.Equal(2, rotate.Steps);
        Assert.Equal(weaponId, launch.WeaponTypeId);

        Assert.Throws<ArgumentNullException>(() => move.Execute(null!));
        Assert.Throws<ArgumentNullException>(() => rotate.Execute(null!));
        Assert.Throws<ArgumentNullException>(() => launch.Execute(null!));
        Assert.Throws<ArgumentNullException>(() => noop.Execute(null!));

        IBattleCommand[] commands = [move, rotate, launch, noop];
        foreach (IBattleCommand command in commands)
        {
            Assert.True(command.Execute(context).IsSuccess);
        }

        Assert.Equal(
            [$"Move:{shipId}", $"Rotate:{shipId}:CounterClockwise:2", $"Launch:{shipId}:torpedo"],
            context.Log);
    }

    [Fact]
    public void MacroBattleCommand_ShouldValidateExecuteInOrderBeImmutableAndSupportNesting()
    {
        ShipId shipId = ShipId.New();
        ShipId otherShipId = ShipId.New();
        WeaponTypeId weaponId = WeaponTypeId.Create("torpedo");
        MoveShipCommand move = MoveShipCommand.Create(shipId).Value;
        RotateShipCommand rotate = RotateShipCommand.Create(shipId, RotationDirection.Clockwise).Value;
        LaunchMissileCommand launch = LaunchMissileCommand.Create(shipId, weaponId).Value;
        NullBattleCommand noop = NullBattleCommand.Create(shipId).Value;
        MoveShipCommand otherMove = MoveShipCommand.Create(otherShipId).Value;

        Assert.Throws<ArgumentNullException>(() => MacroBattleCommand.Create(shipId, null!));
        Assert.Equal("Command.EmptyShipId", MacroBattleCommand.Create(default, [move]).Error!.Code);
        Assert.Equal("Command.NullNestedCommand", MacroBattleCommand.Create(shipId, [move, null!]).Error!.Code);
        Assert.Equal("Command.MismatchedShipId", MacroBattleCommand.Create(shipId, [move, otherMove]).Error!.Code);
        Assert.Equal("Command.EmptyMacro", MacroBattleCommand.Create(shipId, []).Error!.Code);

        List<IBattleCommand> source = [rotate, move, launch];
        MacroBattleCommand inner = MacroBattleCommand.Create(shipId, [noop, rotate]).Value;
        MacroBattleCommand macro = MacroBattleCommand.Create(shipId, source).Value;
        MacroBattleCommand macroCopy = MacroBattleCommand.Create(shipId, [rotate, move, launch]).Value;
        MacroBattleCommand nested = MacroBattleCommand.Create(shipId, [inner, launch]).Value;

        source.Clear();
        Assert.Equal(3, macro.Commands.Count);
        Assert.Throws<NotSupportedException>(() => ((IList<IBattleCommand>)macro.Commands)[0] = otherMove);

        Assert.Equal(MacroBattleCommand.CanonicalType, macro.CommandType);
        Assert.Equal(shipId, macro.ShipId);
        Assert.True(macro.Equals(macroCopy));
        Assert.True(macro.Equals((object)macroCopy));
        Assert.Equal(macro.GetHashCode(), macroCopy.GetHashCode());
        Assert.False(macro.Equals(inner));
        Assert.False(macro.Equals(MacroBattleCommand.Create(otherShipId, [otherMove]).Value));
        Assert.False(macro.Equals(null));
        Assert.False(macro.Equals((object?)"other"));
        Assert.Throws<ArgumentNullException>(() => macro.Execute(null!));

        RecordingCommandContext successContext = new();
        Assert.True(nested.Execute(successContext).IsSuccess);
        Assert.Equal([$"Rotate:{shipId}:Clockwise:1", $"Launch:{shipId}:torpedo"], successContext.Log);

        // Failure on the intermediate Move command must execute Rotate and skip Launch.
        RecordingCommandContext failingContext = new(failOnMove: true);
        DomainResult failed = macro.Execute(failingContext);
        Assert.True(failed.IsFailure);
        Assert.Equal("Context.MoveBlocked", failed.Error.Code);
        Assert.Equal([$"Rotate:{shipId}:Clockwise:1"], failingContext.Log);
    }

    [Fact]
    public void Commands_PolymorphicAndConcreteJsonRoundTrip_ShouldPreservePayloadsAndValidate()
    {
        ShipId shipId = ShipId.New();
        ShipId otherShipId = ShipId.New();
        WeaponTypeId weaponId = WeaponTypeId.Create("plasma");

        MoveShipCommand move = MoveShipCommand.Create(shipId).Value;
        RotateShipCommand rotate = RotateShipCommand.Create(shipId, RotationDirection.CounterClockwise, 3).Value;
        LaunchMissileCommand launch = LaunchMissileCommand.Create(shipId, weaponId).Value;
        NullBattleCommand noop = NullBattleCommand.Create(shipId).Value;
        MacroBattleCommand innerMacro = MacroBattleCommand.Create(shipId, [noop, rotate]).Value;
        MacroBattleCommand outerMacro = MacroBattleCommand.Create(shipId, [innerMacro, move, launch]).Value;

        Assert.Equal(move, JsonSerializer.Deserialize<MoveShipCommand>(JsonSerializer.Serialize(move)));
        Assert.Equal(rotate, JsonSerializer.Deserialize<RotateShipCommand>(JsonSerializer.Serialize(rotate)));
        Assert.Equal(launch, JsonSerializer.Deserialize<LaunchMissileCommand>(JsonSerializer.Serialize(launch)));
        Assert.Equal(noop, JsonSerializer.Deserialize<NullBattleCommand>(JsonSerializer.Serialize(noop)));
        Assert.Equal(outerMacro, JsonSerializer.Deserialize<MacroBattleCommand>(JsonSerializer.Serialize(outerMacro)));

        IReadOnlyList<IBattleCommand> queue = [move, rotate, launch, noop, outerMacro];
        string queueJson = JsonSerializer.Serialize(queue);
        Assert.DoesNotContain("CommandType", queueJson, StringComparison.Ordinal);

        IReadOnlyList<IBattleCommand>? restoredQueue = JsonSerializer.Deserialize<IReadOnlyList<IBattleCommand>>(queueJson);
        Assert.NotNull(restoredQueue);
        Assert.Equal(queue, restoredQueue);

        string idJson = shipId.ToString();
        string otherIdJson = otherShipId.ToString();
        Assert.Throws<ArgumentException>(() => new MoveShipCommand(default));
        Assert.Throws<ArgumentException>(() => new LaunchMissileCommand(default, weaponId));
        Assert.Throws<ArgumentException>(() => new NullBattleCommand(default));
        Assert.Throws<ArgumentException>(() => JsonSerializer.Deserialize<MoveShipCommand>("{}"));
        Assert.Throws<ArgumentException>(() => JsonSerializer.Deserialize<RotateShipCommand>(
            $$"""{"ShipId":"{{idJson}}","Direction":99,"Steps":1}"""));
        Assert.Throws<ArgumentException>(() => JsonSerializer.Deserialize<RotateShipCommand>(
            $$"""{"ShipId":"{{idJson}}","Direction":1,"Steps":0}"""));
        Assert.Throws<ArgumentException>(() => JsonSerializer.Deserialize<LaunchMissileCommand>(
            $$"""{"ShipId":"{{idJson}}"}"""));
        Assert.Throws<ArgumentNullException>(() => JsonSerializer.Deserialize<MacroBattleCommand>(
            $$"""{"ShipId":"{{idJson}}","Commands":null}"""));
        Assert.Throws<ArgumentException>(() => JsonSerializer.Deserialize<MacroBattleCommand>(
            $$"""{"ShipId":"{{idJson}}","Commands":[]}"""));
        Assert.Throws<ArgumentException>(() => JsonSerializer.Deserialize<MacroBattleCommand>(
            $$"""{"ShipId":"{{idJson}}","Commands":[{"$type":"Battle.Move","ShipId":"{{otherIdJson}}"}]}"""));
    }

    [Fact]
    public void TelemetryAndBotDecisionContext_ShouldValidateCopyDefensivelyAndRoundTripJson()
    {
        FleetId fleetId = FleetId.New();
        ShipId shipId = ShipId.New();
        MissileId missileId = MissileId.New();
        ShipClassId classId = ShipClassId.Create("corvette");
        WeaponTypeId weaponId = WeaponTypeId.Create("torpedo");
        SectorBounds bounds = SectorBounds.CreateFromSize(100.0, 100.0).Value;
        DiscreteAngle heading = DiscreteAngle.Create(2, 8).Value;
        HitPoints shield = HitPoints.Create(10, 20).Value;
        HitPoints hull = HitPoints.Create(50, 50).Value;

        Assert.Throws<ArgumentException>(() => new ShipTelemetry(default, fleetId, classId, Vector2D.Zero, heading, 5.0, shield, hull, ShipStatus.Alive));
        Assert.Throws<ArgumentException>(() => new ShipTelemetry(shipId, default, classId, Vector2D.Zero, heading, 5.0, shield, hull, ShipStatus.Alive));
        Assert.Throws<ArgumentException>(() => new ShipTelemetry(shipId, fleetId, default, Vector2D.Zero, heading, 5.0, shield, hull, ShipStatus.Alive));
        Assert.Throws<ArgumentException>(() => new ShipTelemetry(shipId, fleetId, classId, Vector2D.Zero, default, 5.0, shield, hull, ShipStatus.Alive));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ShipTelemetry(shipId, fleetId, classId, Vector2D.Zero, heading, -1.0, shield, hull, ShipStatus.Alive));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ShipTelemetry(shipId, fleetId, classId, Vector2D.Zero, heading, double.NaN, shield, hull, ShipStatus.Alive));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ShipTelemetry(shipId, fleetId, classId, Vector2D.Zero, heading, 5.0, shield, hull, (ShipStatus)99));

        Assert.Throws<ArgumentException>(() => new MissileTelemetry(default, fleetId, shipId, weaponId, Vector2D.Zero, Vector2D.UnitX, true));
        Assert.Throws<ArgumentException>(() => new MissileTelemetry(missileId, default, shipId, weaponId, Vector2D.Zero, Vector2D.UnitX, true));
        Assert.Throws<ArgumentException>(() => new MissileTelemetry(missileId, fleetId, default, weaponId, Vector2D.Zero, Vector2D.UnitX, true));
        Assert.Throws<ArgumentException>(() => new MissileTelemetry(missileId, fleetId, shipId, default, Vector2D.Zero, Vector2D.UnitX, true));

        ShipTelemetry shipTelemetry = new(shipId, fleetId, classId, Vector2D.Create(10.0, 20.0).Value, heading, 5.0, shield, hull, ShipStatus.Alive);
        MissileTelemetry missileTelemetry = new(missileId, fleetId, shipId, weaponId, Vector2D.Create(15.0, 20.0).Value, Vector2D.Create(8.0, 0.0).Value, true);

        Assert.Equal(shipTelemetry, JsonSerializer.Deserialize<ShipTelemetry>(JsonSerializer.Serialize(shipTelemetry)));
        Assert.Equal(missileTelemetry, JsonSerializer.Deserialize<MissileTelemetry>(JsonSerializer.Serialize(missileTelemetry)));

        Assert.Throws<ArgumentException>(() => new BotDecisionContext(default, 0, bounds, [], [], []));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BotDecisionContext(fleetId, -1, bounds, [], [], []));
        Assert.Throws<ArgumentException>(() => new BotDecisionContext(fleetId, 0, default, [], [], []));
        Assert.Throws<ArgumentNullException>(() => new BotDecisionContext(fleetId, 0, bounds, null!, [], []));
        Assert.Throws<ArgumentNullException>(() => new BotDecisionContext(fleetId, 0, bounds, [], null!, []));
        Assert.Throws<ArgumentNullException>(() => new BotDecisionContext(fleetId, 0, bounds, [], [], null!));
        Assert.Throws<ArgumentException>(() => new BotDecisionContext(fleetId, 0, bounds, [null!], [], []));

        List<ShipTelemetry> friendlySource = [shipTelemetry];
        List<MissileTelemetry> missileSource = [missileTelemetry];
        BotDecisionContext decisionContext = new(fleetId, 5, bounds, friendlySource, [], missileSource);

        // Mutating caller lists or attempting to mutate context lists must not corrupt BotDecisionContext.
        friendlySource.Clear();
        missileSource.Clear();
        Assert.Single(decisionContext.FriendlyShips);
        Assert.Single(decisionContext.VisibleMissiles);
        Assert.Throws<NotSupportedException>(() => ((IList<ShipTelemetry>)decisionContext.FriendlyShips).Clear());

        Assert.Equal(fleetId, decisionContext.FleetId);
        Assert.Equal(5, decisionContext.TickNumber);
        Assert.Equal(bounds, decisionContext.SectorBounds);
        Assert.Empty(decisionContext.VisibleEnemyShips);

        BotDecisionContext? restoredContext =
            JsonSerializer.Deserialize<BotDecisionContext>(JsonSerializer.Serialize(decisionContext));
        Assert.NotNull(restoredContext);
        Assert.Equal(decisionContext.FleetId, restoredContext.FleetId);
        Assert.Equal(decisionContext.TickNumber, restoredContext.TickNumber);
        Assert.Equal(decisionContext.FriendlyShips, restoredContext.FriendlyShips);
        Assert.Equal(decisionContext.VisibleMissiles, restoredContext.VisibleMissiles);

        IBattleCommand expectedCommand = MoveShipCommand.Create(shipId).Value;
        IBotCommandSource bot = new StaticBotCommandSource([expectedCommand]);
        IReadOnlyList<IBattleCommand> emitted = bot.GetCommands(decisionContext);

        Assert.Single(emitted);
        Assert.Same(expectedCommand, emitted[0]);
    }

    private sealed class RecordingCommandContext(bool failOnMove = false) : IBattleCommandContext
    {
        public List<string> Log { get; } = [];

        public DomainResult MoveShip(ShipId shipId)
        {
            if (failOnMove)
            {
                return DomainResult.Failure("Context.MoveBlocked", "Movement blocked.");
            }

            Log.Add($"Move:{shipId}");
            return DomainResult.Success();
        }

        public DomainResult RotateShip(ShipId shipId, RotationDirection direction, int steps)
        {
            Log.Add($"Rotate:{shipId}:{direction}:{steps}");
            return DomainResult.Success();
        }

        public DomainResult LaunchMissile(ShipId shipId, WeaponTypeId weaponTypeId)
        {
            Log.Add($"Launch:{shipId}:{weaponTypeId}");
            return DomainResult.Success();
        }
    }

    private sealed class StaticBotCommandSource(IReadOnlyList<IBattleCommand> commands) : IBotCommandSource
    {
        public IReadOnlyList<IBattleCommand> GetCommands(BotDecisionContext context)
        {
            ArgumentNullException.ThrowIfNull(context);
            return commands;
        }
    }
}
