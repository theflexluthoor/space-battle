using System.Text.Json;
using System.Text.Json.Serialization;

using SpaceBattle.BattleCore.Abstractions;
using SpaceBattle.BattleCore.Catalogs;
using SpaceBattle.BattleCore.Commands;
using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;
using SpaceBattle.Rules.Commands;
using SpaceBattle.Rules.Transactions;

namespace SpaceBattle.Rules.Tests;

public sealed class BridgeAndTransactionsTests
{
    [Fact]
    public async Task BridgeBattleCommand_ShouldSupportTransparentReplacementAndO1Stop()
    {
        ShipId shipId = ShipId.New();
        ShipId otherShipId = ShipId.New();
        MoveShipCommand move = MoveShipCommand.Create(shipId).Value;
        RotateShipCommand rotate = RotateShipCommand.Create(shipId, RotationDirection.Clockwise).Value;
        MoveShipCommand otherMove = MoveShipCommand.Create(otherShipId).Value;

        Assert.Equal("BridgeCommand.NullCommand", BridgeBattleCommand.Create(null!).Error!.Code);
        Assert.Equal("BridgeCommand.EmptyShipId", BridgeBattleCommand.Create(new EmptyShipIdCommand()).Error!.Code);

        BridgeBattleCommand bridge = BridgeBattleCommand.Create(move).Value;
        Assert.Equal(shipId, bridge.ShipId);
        Assert.Equal(MoveShipCommand.CanonicalType, bridge.CommandType);
        Assert.False(bridge.IsStopped);

        Assert.Throws<ArgumentNullException>(() => bridge.Execute(null!));

        RecordingCommandContext context = new();
        Assert.True(bridge.Execute(context).IsSuccess);
        Assert.Equal(["Move"], context.Log);

        // Transparently swap inner command (Bridge pattern) + cyclic reference protection
        Assert.Equal("BridgeCommand.NullCommand", bridge.ReplaceWith(null!).Error!.Code);
        Assert.Equal("BridgeCommand.MismatchedShipId", bridge.ReplaceWith(otherMove).Error!.Code);
        Assert.Equal("BridgeCommand.CyclicReference", bridge.ReplaceWith(bridge).Error!.Code);

        BridgeBattleCommand outerBridge = BridgeBattleCommand.Create(bridge).Value;
        Assert.Equal("BridgeCommand.CyclicReference", bridge.ReplaceWith(outerBridge).Error!.Code);

        BridgeBattleCommand chainBridge = BridgeBattleCommand.Create(rotate).Value;
        Assert.True(bridge.ReplaceWith(chainBridge).IsSuccess);
        Assert.Equal(RotateShipCommand.CanonicalType, bridge.CommandType);
        Assert.True(bridge.Execute(context).IsSuccess);
        Assert.Equal(["Move", "Rotate"], context.Log);

        // O(1) Stop replaces inner command with NullBattleCommand
        bridge.Stop();
        Assert.True(bridge.IsStopped);
        Assert.Equal(NullBattleCommand.CanonicalType, bridge.CommandType);
        Assert.True(bridge.Execute(context).IsSuccess);
        Assert.Equal(["Move", "Rotate"], context.Log);

        // Concurrent opposing ReplaceWith(A->B / B->A) never forms a cycle.
        for (int iteration = 0; iteration < 200; iteration++)
        {
            BridgeBattleCommand a = BridgeBattleCommand.Create(move).Value;
            BridgeBattleCommand b = BridgeBattleCommand.Create(rotate).Value;
            using Barrier barrier = new(2);
            Task<DomainResult> t1 = Task.Run(() =>
            {
                barrier.SignalAndWait();
                return a.ReplaceWith(b);
            });
            Task<DomainResult> t2 = Task.Run(() =>
            {
                barrier.SignalAndWait();
                return b.ReplaceWith(a);
            });
            DomainResult[] outcomes = await Task.WhenAll(t1, t2);
            Assert.Equal(1, outcomes.Count(static r => r.IsSuccess));
            Assert.Equal(1, outcomes.Count(static r => r.IsFailure && r.Error.Code == "BridgeCommand.CyclicReference"));
        }
    }

    [Fact]
    public void RuleStateKey_ShouldValidateCompareAndFormatDeterministically()
    {
        ShipId lowShip = ShipId.Parse("00000000-0000-0000-0000-000000000001");
        ShipId highShip = ShipId.Parse("ffffffff-ffff-ffff-ffff-ffffffffffff");

        Assert.Equal("RuleStateKey.EmptyShipId", RuleStateKey.Create(default, "Fuel").Error!.Code);
        Assert.Equal("RuleStateKey.EmptyPropertyName", RuleStateKey.Create(lowShip, "   ").Error!.Code);

        RuleStateKey empty = default;
        Assert.True(empty.IsEmpty);
        Assert.Equal(string.Empty, empty.PropertyName);

        RuleStateKey ammo = RuleStateKey.Create(lowShip, " Ammo ").Value;
        RuleStateKey ammoCopy = RuleStateKey.Create(lowShip, "Ammo").Value;
        RuleStateKey fuel = RuleStateKey.Create(lowShip, "Fuel").Value;
        RuleStateKey highAmmo = RuleStateKey.Create(highShip, "Ammo").Value;

        Assert.False(ammo.IsEmpty);
        Assert.Equal("Ammo", ammo.PropertyName);
        Assert.Equal($"{lowShip}:Ammo", ammo.ToString());
        Assert.Equal(ammo, ammoCopy);
        Assert.NotEqual(ammo, fuel);
        Assert.NotEqual(ammo, highAmmo);
        Assert.Equal(ammo.GetHashCode(), ammoCopy.GetHashCode());

        // Compare by PropertyName when ShipId matches, and by ShipId when ShipId differs
        Assert.True(ammo < fuel);
        Assert.True(ammo <= fuel);
        Assert.True(ammo <= ammoCopy);
        Assert.True(fuel > ammo);
        Assert.True(fuel >= ammo);
        Assert.True(ammo >= ammoCopy);
        Assert.True(fuel < highAmmo);
        Assert.False(highAmmo < fuel);
        Assert.False(ammo > fuel);

        // JSON round-trip including WhenWritingDefault and invalid payload guards
        JsonSerializerOptions options = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault };
        Assert.Equal(ammo, JsonSerializer.Deserialize<RuleStateKey>(JsonSerializer.Serialize(ammo, options), options));
        Assert.Throws<JsonException>(() => JsonSerializer.Serialize(default(RuleStateKey), options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<RuleStateKey>(
            $"{{\"ShipId\":\"{lowShip}\",\"PropertyName\":null}}", options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<RuleStateKey>(
            $"{{\"ShipId\":\"{lowShip}\",\"PropertyName\":\"   \"}}", options));
    }

    [Fact]
    public void TransactionalStateStore_2PCJournal_ShouldCommitMergeAndRollbackConsistently()
    {
        TransactionalStateStore<int> store = new();
        ShipId shipId = ShipId.New();
        RuleStateKey fuelKey = RuleStateKey.Create(shipId, "Fuel").Value;
        RuleStateKey ammoKey = RuleStateKey.Create(shipId, "Ammo").Value;

        Assert.False(store.HasActiveTransaction);
        Assert.Null(store.ActiveTransactionId);
        Assert.False(store.TryGetValue(fuelKey, out _));
        Assert.Null(store.GetTransactionStatus(Guid.NewGuid()));
        Assert.Equal("Transaction.EmptyKey", store.SetValue(default, 10).Error!.Code);

        // Non-transactional seed
        Assert.True(store.SetValue(fuelKey, 100).IsSuccess);
        Assert.True(store.TryGetValue(fuelKey, out int initialFuel));
        Assert.Equal(100, initialFuel);

        // Inactive commit / rollback rejected
        Assert.Equal("Transaction.NotActive", store.CommitTransaction(Guid.NewGuid()).Error!.Code);
        Assert.Equal("Transaction.NotActive", store.RollbackTransaction(Guid.NewGuid()).Error!.Code);

        // Tx1: update fuel 100 -> 80 and add ammo 5; verify read-your-own-writes and duplicate begin guard
        Guid tx1 = store.BeginTransaction().Value;
        Assert.True(store.HasActiveTransaction);
        Assert.Equal(tx1, store.ActiveTransactionId);
        Assert.Equal(TransactionStatus.InProgress, store.GetTransactionStatus(tx1));
        Assert.Equal("Transaction.AlreadyActive", store.BeginTransaction().Error!.Code);

        Assert.True(store.SetValue(fuelKey, 80).IsSuccess);
        Assert.True(store.SetValue(ammoKey, 5).IsSuccess);
        Assert.True(store.TryGetValue(fuelKey, out int tx1Fuel));
        Assert.Equal(80, tx1Fuel);
        Assert.True(store.CommitTransaction(tx1).IsSuccess);
        Assert.Equal(TransactionStatus.Committed, store.GetTransactionStatus(tx1));
        Assert.False(store.HasActiveTransaction);

        // Tx2: writes fuel 80 -> 60 (triggers Phase-2 merge of committed 80 into main table!), then rolls back!
        Guid tx2 = store.BeginTransaction().Value;
        Assert.True(store.SetValue(fuelKey, 60).IsSuccess);
        Assert.True(store.TryGetValue(fuelKey, out int tx2Fuel));
        Assert.Equal(60, tx2Fuel);
        Assert.True(store.RollbackTransaction(tx2).IsSuccess);
        Assert.Equal(TransactionStatus.RolledBack, store.GetTransactionStatus(tx2));

        // Rolled-back journal entry is ignored -> reads Phase-2 merged committed value 80!
        Assert.True(store.TryGetValue(fuelKey, out int afterRollbackFuel));
        Assert.Equal(80, afterRollbackFuel);

        // Tx3 overwrites rolled-back journal entry cleanly and commits
        Guid tx3 = store.BeginTransaction().Value;
        Assert.True(store.SetValue(fuelKey, 70).IsSuccess);
        Assert.True(store.CommitTransaction(tx3).IsSuccess);
        Assert.True(store.TryGetValue(fuelKey, out int afterTx3Fuel));
        Assert.Equal(70, afterTx3Fuel);

        // ExecuteAtomic: success, failure rollback, exception rollback, nested conflict
        Assert.Throws<ArgumentNullException>(() => store.ExecuteAtomic(null!));

        DomainResult atomicSuccess = store.ExecuteAtomic(() =>
        {
            _ = store.SetValue(fuelKey, 55);
            return DomainResult.Success();
        });
        Assert.True(atomicSuccess.IsSuccess);
        Assert.True(store.TryGetValue(fuelKey, out int afterAtomicSuccess));
        Assert.Equal(55, afterAtomicSuccess);

        DomainResult atomicFailure = store.ExecuteAtomic(() =>
        {
            _ = store.SetValue(fuelKey, 10);
            return DomainResult.Failure("Move.Blocked", "Insufficient clearance.");
        });
        Assert.True(atomicFailure.IsFailure);
        Assert.True(store.TryGetValue(fuelKey, out int afterAtomicFailure));
        Assert.Equal(55, afterAtomicFailure);

        Assert.Throws<InvalidOperationException>(() => store.ExecuteAtomic(() =>
        {
            _ = store.SetValue(fuelKey, 0);
            throw new InvalidOperationException("Simulated unexpected fault.");
        }));
        Assert.False(store.HasActiveTransaction);
        Assert.True(store.TryGetValue(fuelKey, out int afterException));
        Assert.Equal(55, afterException);

        // Nested ExecuteAtomic while a transaction is active returns failure without corrupting outer tx
        Guid outer = store.BeginTransaction().Value;
        Assert.Equal("Transaction.CannotCompactWhileActive", store.Compact().Error!.Code);
        DomainResult nestedResult = store.ExecuteAtomic(() => DomainResult.Success());
        Assert.Equal("Transaction.AlreadyActive", nestedResult.Error!.Code);
        Assert.True(store.RollbackTransaction(outer).IsSuccess);

        // Compact ("vacuum" from PRAC04) flushes committed journal entries into main table,
        // discards rolled-back entries, and clears completed transaction metadata.
        RuleStateKey tempKey = RuleStateKey.Create(shipId, "Temp").Value;
        _ = store.ExecuteAtomic(() =>
        {
            _ = store.SetValue(tempKey, 999);
            return DomainResult.Failure("Temp.Abort", "Abort temp write.");
        });
        Assert.True(store.JournalCount > 0);
        Assert.True(store.TrackedTransactionCount > 0);

        Assert.True(store.Compact().IsSuccess);
        Assert.Equal(0, store.JournalCount);
        Assert.Equal(0, store.TrackedTransactionCount);
        Assert.True(store.TryGetValue(fuelKey, out int postCompactFuel));
        Assert.Equal(55, postCompactFuel);
        Assert.True(store.TryGetValue(ammoKey, out int postCompactAmmo));
        Assert.Equal(5, postCompactAmmo);
        Assert.False(store.TryGetValue(tempKey, out _));
    }

    [Fact]
    public void BridgeCurrentCommand_And_TransactionalBattleCommand_ShouldCommitOrRollbackAtomically()
    {
        ShipId shipId = ShipId.New();
        MoveShipCommand move = MoveShipCommand.Create(shipId).Value;
        BridgeBattleCommand bridge = BridgeBattleCommand.Create(move).Value;
        Assert.Same(move, bridge.CurrentCommand);
        bridge.Stop();
        Assert.IsType<NullBattleCommand>(bridge.CurrentCommand);

        TransactionalStateStore<int> store = new();
        RuleStateKey key = RuleStateKey.Create(shipId, "fuel").Value;
        Assert.True(store.SetValue(key, 100).IsSuccess);

        Assert.Throws<ArgumentNullException>(() => new TransactionalBattleCommand<int>(null!, store));
        Assert.Throws<ArgumentNullException>(() => new TransactionalBattleCommand<int>(move, null!));

        // 1. Failing command triggers automatic 2PC rollback
        DelegateStateCommand failingStep = new(shipId, "Test.Fail", () =>
        {
            _ = store.SetValue(key, 25);
            return DomainResult.Failure("Step.Failed", "Simulated failure.");
        });
        TransactionalBattleCommand<int> failingTx = new(failingStep, store);
        Assert.Equal(shipId, failingTx.ShipId);
        Assert.Equal("Test.Fail", failingTx.CommandType);
        Assert.Throws<ArgumentNullException>(() => failingTx.Execute(null!));

        DomainResult failResult = failingTx.Execute(new RecordingCommandContext());
        Assert.True(failResult.IsFailure);
        Assert.True(store.TryGetValue(key, out int afterRollback));
        Assert.Equal(100, afterRollback);

        // 2. Succeeding command commits atomically
        DelegateStateCommand succeedingStep = new(shipId, "Test.Commit", () =>
        {
            _ = store.SetValue(key, 70);
            return DomainResult.Success();
        });
        TransactionalBattleCommand<int> commitTx = new(succeedingStep, store);
        Assert.True(commitTx.Execute(new RecordingCommandContext()).IsSuccess);
        Assert.True(store.TryGetValue(key, out int afterCommit));
        Assert.Equal(70, afterCommit);

        // 3. MacroBattleCommand([MoveShip, Fail]) wrapped in TransactionalBattleCommand rolls back
        // strictly TransactionalStateStore state; side effects applied via IBattleCommandContext remain.
        RecordingCommandContext macroCtx = new();
        MacroBattleCommand macroWithMoveAndFail = MacroBattleCommand.Create(
            shipId,
            [
                move,
                new DelegateStateCommand(shipId, "Test.StoreFail", () =>
                {
                    _ = store.SetValue(key, 15);
                    return DomainResult.Failure("Step2.Failed", "Second step failed.");
                }),
            ]).Value;
        TransactionalBattleCommand<int> macroTx = new(macroWithMoveAndFail, store);
        DomainResult macroResult = macroTx.Execute(macroCtx);
        Assert.True(macroResult.IsFailure);
        Assert.Equal("Step2.Failed", macroResult.Error.Code);
        Assert.True(store.TryGetValue(key, out int afterMacroRollback));
        Assert.Equal(70, afterMacroRollback);
        Assert.Equal(["Move"], macroCtx.Log);

        // 4. ExecuteAtomic propagates commit/rollback failures instead of swallowing them.
        Guid? leakedManualTx = null;
        DomainResult tamperedCommit = store.ExecuteAtomic(() =>
        {
            _ = store.RollbackTransaction(store.ActiveTransactionId!.Value);
            return DomainResult.Success();
        });
        Assert.True(tamperedCommit.IsFailure);
        Assert.Equal("Transaction.NotActive", tamperedCommit.Error.Code);

        DomainResult tamperedRollback = store.ExecuteAtomic(() =>
        {
            _ = store.RollbackTransaction(store.ActiveTransactionId!.Value);
            return DomainResult.Failure("Op.Failed", "Operation failed after manual rollback.");
        });
        Assert.True(tamperedRollback.IsFailure);
        Assert.Equal("Transaction.NotActive", tamperedRollback.Error.Code);

        InvalidOperationException wrappedEx = Assert.Throws<InvalidOperationException>(() =>
            store.ExecuteAtomic(() =>
            {
                _ = store.CommitTransaction(store.ActiveTransactionId!.Value);
                leakedManualTx = store.BeginTransaction().Value;
                throw new InvalidOperationException("Boom after manual commit.");
            }));
        Assert.IsType<InvalidOperationException>(wrappedEx.InnerException);
        Assert.True(store.RollbackTransaction(leakedManualTx!.Value).IsSuccess);
    }

    private sealed class DelegateStateCommand(ShipId shipId, string commandType, Func<DomainResult> action) : IBattleCommand
    {
        public ShipId ShipId => shipId;

        public string CommandType => commandType;

        public DomainResult Execute(IBattleCommandContext context)
        {
            return action();
        }
    }

    private sealed class EmptyShipIdCommand : IBattleCommand
    {
        public ShipId ShipId => default;

        public string CommandType => "Test.Empty";

        public DomainResult Execute(IBattleCommandContext context)
        {
            return DomainResult.Success();
        }
    }

    private sealed class RecordingCommandContext : IBattleCommandContext
    {
        public List<string> Log { get; } = [];

        public DomainResult MoveShip(ShipId shipId)
        {
            Log.Add("Move");
            return DomainResult.Success();
        }

        public DomainResult RotateShip(ShipId shipId, RotationDirection direction, int steps)
        {
            Log.Add("Rotate");
            return DomainResult.Success();
        }

        public DomainResult LaunchMissile(ShipId shipId, WeaponTypeId weaponTypeId)
        {
            Log.Add("Launch");
            return DomainResult.Success();
        }
    }
}
