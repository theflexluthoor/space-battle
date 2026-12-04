using SpaceBattle.BattleCore.Abstractions;
using SpaceBattle.BattleCore.Catalogs;
using SpaceBattle.BattleCore.Commands;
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
    public void MacroBattleCommand_ShouldValidateExecuteInOrderAndShortCircuitOnFailure()
    {
        ShipId shipId = ShipId.New();
        ShipId otherShipId = ShipId.New();
        MoveShipCommand move = MoveShipCommand.Create(shipId).Value;
        RotateShipCommand rotate = RotateShipCommand.Create(shipId, RotationDirection.Clockwise).Value;
        MoveShipCommand otherMove = MoveShipCommand.Create(otherShipId).Value;

        Assert.Throws<ArgumentNullException>(() => MacroBattleCommand.Create(shipId, null!));
        Assert.Equal("Command.EmptyShipId", MacroBattleCommand.Create(default, [move]).Error!.Code);
        Assert.Equal("Command.NullNestedCommand", MacroBattleCommand.Create(shipId, [move, null!]).Error!.Code);
        Assert.Equal("Command.MismatchedShipId", MacroBattleCommand.Create(shipId, [move, otherMove]).Error!.Code);
        Assert.Equal("Command.EmptyMacro", MacroBattleCommand.Create(shipId, []).Error!.Code);

        MacroBattleCommand macro = MacroBattleCommand.Create(shipId, [move, rotate]).Value;
        Assert.Equal(MacroBattleCommand.CanonicalType, macro.CommandType);
        Assert.Equal(shipId, macro.ShipId);
        Assert.Equal(2, macro.Commands.Count);
        Assert.Throws<ArgumentNullException>(() => macro.Execute(null!));

        RecordingCommandContext successContext = new();
        Assert.True(macro.Execute(successContext).IsSuccess);
        Assert.Equal([$"Move:{shipId}", $"Rotate:{shipId}:Clockwise:1"], successContext.Log);

        RecordingCommandContext failingContext = new(failOnMove: true);
        DomainResult failed = macro.Execute(failingContext);
        Assert.True(failed.IsFailure);
        Assert.Equal("Context.MoveBlocked", failed.Error.Code);
        Assert.Empty(failingContext.Log);
    }

    [Fact]
    public void BotDecisionContextAndSource_ShouldValidateAndProduceCommands()
    {
        FleetId fleetId = FleetId.New();
        SectorBounds bounds = SectorBounds.CreateFromSize(100.0, 100.0).Value;

        Assert.Throws<ArgumentException>(() => new BotDecisionContext(default, 0, bounds, [], [], []));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BotDecisionContext(fleetId, -1, bounds, [], [], []));
        Assert.Throws<ArgumentException>(() => new BotDecisionContext(fleetId, 0, default, [], [], []));
        Assert.Throws<ArgumentNullException>(() => new BotDecisionContext(fleetId, 0, bounds, null!, [], []));
        Assert.Throws<ArgumentNullException>(() => new BotDecisionContext(fleetId, 0, bounds, [], null!, []));
        Assert.Throws<ArgumentNullException>(() => new BotDecisionContext(fleetId, 0, bounds, [], [], null!));

        BotDecisionContext decisionContext = new(fleetId, 5, bounds, [], [], []);
        Assert.Equal(fleetId, decisionContext.FleetId);
        Assert.Equal(5, decisionContext.TickNumber);
        Assert.Equal(bounds, decisionContext.SectorBounds);
        Assert.Empty(decisionContext.FriendlyShips);
        Assert.Empty(decisionContext.VisibleEnemyShips);
        Assert.Empty(decisionContext.VisibleMissiles);

        IBattleCommand expectedCommand = MoveShipCommand.Create(ShipId.New()).Value;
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
