using System.Globalization;

using SpaceBattle.App.Composition;
using SpaceBattle.BattleCore.Abstractions;
using SpaceBattle.BattleCore.Catalogs;
using SpaceBattle.BattleCore.Commands;
using SpaceBattle.BattleCore.Entities;
using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;
using SpaceBattle.Rules.Bus;
using SpaceBattle.Rules.Commands;
using SpaceBattle.Rules.Resources;
using SpaceBattle.Rules.Scoping;
using SpaceBattle.Rules.Transactions;

namespace SpaceBattle.App.Demo;

/// <summary>
/// Target interface used to demonstrate runtime reflection-generated Adapters via <see cref="DynamicAdapterGenerator"/> (PRAC02, LEC06).
/// </summary>
public interface ITelemetryProbeAdapter
{
    int Energy { get; set; }

    string Describe(string prefix);
}

/// <summary>
/// Live verification summary of every course-practice pattern wired into the runtime (PRAC01–PRAC06, LEC05–LEC07).
/// </summary>
public sealed record CoursePatternsReport(
    int HotReloadVersionBefore,
    int HotReloadVersionAfter,
    int FuelMoveCostAfterReload,
    bool ScopedCommandRestoredPreviousScope,
    bool BridgeStopCancelledInO1,
    bool TwoPhaseCommitRolledBackOnFailure,
    int TransactionStoreValueAfterRollback,
    string DynamicAdapterResult,
    int MacroBuilderReplicas,
    int IoCMacroCommandSteps,
    string Summary);

/// <summary>
/// Exercises all live course-practice mechanisms on the active <see cref="SpaceBattleCompositionRoot"/>
/// (4-level IoC HotSwap, ScopedBattleCommand, BridgeBattleCommand O(1) Stop, TransactionalBattleCommand journal rollback,
/// DynamicAdapterGenerator, IoC Commands.Macro, and LSP MacroBuilders).
/// </summary>
public static class CoursePatternsShowcase
{
    public static CoursePatternsReport ExecuteLiveVerification(
        SpaceBattleCompositionRoot root,
        int hotReloadMoveCost = 3)
    {
        ArgumentNullException.ThrowIfNull(root);

        int clampedMoveCost = Math.Clamp(hotReloadMoveCost, 1, 10);

        // 1. 4-Level IoC Scope Hierarchy + HotSwapProxyRuleScope atomic Copy-on-Write Hot Reload (PRAC04/p2)
        int versionBefore = root.HotReloadVersion;
        DictionaryRuleScope sessionScope = root.CreateSessionScope(SessionId.New());
        int versionAfter = root.HotSwapDefaultRuleConfigs(
            fuelConfig: FuelConsumptionConfig.Create(moveCost: clampedMoveCost, rotateCostPerStep: 1).Value);

        IRuleScope savedScope = root.Container.SetCurrentScope(sessionScope);
        int resolvedMoveCost;
        try
        {
            resolvedMoveCost = root.Container.Resolve<FuelConsumptionConfig>(SpaceBattleCompositionRoot.DefaultFuelConfigIoCKey).Value.MoveCost;
        }
        finally
        {
            _ = root.Container.SetCurrentScope(savedScope);
        }

        // 2. ScopedBattleCommand (PRAC04/p1): transparent ThreadLocal scope switch + restore
        ShipId probeShipId = ShipId.New();
        IRuleScope beforeScoped = root.Container.CurrentScope;
        ScopedBattleCommand scopedCmd = new(NullBattleCommand.Create(probeShipId).Value, root.Container, sessionScope);
        _ = scopedCmd.Execute(new RecordingStubContext());
        bool restoredScope = ReferenceEquals(root.Container.CurrentScope, beforeScoped);

        // 3. BridgeBattleCommand (PRAC03/p2, PRAC06/p1): O(1) volatile Stop() via NullBattleCommand
        BridgeBattleCommand bridge = BridgeBattleCommand.Create(MoveShipCommand.Create(probeShipId).Value).Value;
        bridge.Stop();
        RecordingStubContext bridgeCtx = new();
        _ = bridge.Execute(bridgeCtx);
        bool bridgeStoppedO1 = bridge.IsStopped && bridgeCtx.MoveCalls == 0;

        // 4. TransactionalStateStore + TransactionalBattleCommand (PRAC04/p2-p3): store-only journal rollback on failing macro step
        TransactionalStateStore<int> txStore = new();
        RuleStateKey fuelKey = RuleStateKey.Create(probeShipId, "fuel").Value;
        _ = txStore.SetValue(fuelKey, 50);

        IBattleCommand failingMacro = MacroBattleCommand.Create(
            probeShipId,
            [
                new MutatingStateCommand(probeShipId, txStore, fuelKey, newValue: 40, shouldFail: false),
                new MutatingStateCommand(probeShipId, txStore, fuelKey, newValue: 10, shouldFail: true),
            ]).Value;

        TransactionalBattleCommand<int> txCmd = new(failingMacro, txStore);
        DomainResult txResult = txCmd.Execute(new RecordingStubContext());
        _ = txStore.TryGetValue(fuelKey, out int valueAfterRollback);
        bool rolledBack = txResult.IsFailure && valueAfterRollback == 50;

        // 5. DynamicAdapterGenerator + StandardIoCStrategies (IoC.Register, Scopes.New, Adapter, Commands.Macro) (PRAC01, PRAC02, LEC06)
        DictionaryRuleScope adapterScope = root.Container.Resolve<DictionaryRuleScope>(
            StandardIoCStrategies.ScopesNewKey,
            "AdapterDemoScope").Value;
        IRuleScope prevForAdapter = root.Container.CurrentScope;
        string adapterText;
        int macroSteps;
        try
        {
            root.Container.Resolve<Action>(StandardIoCStrategies.ScopesCurrentSetKey, adapterScope).Value();

            string prefix = typeof(ITelemetryProbeAdapter).FullName!;
            root.Container.Resolve<Action>(
                StandardIoCStrategies.RegisterKey,
                $"{prefix}.Energy",
                (Func<object?[], object>)(args => ((Dictionary<string, int>)args[0]!)["energy"])).Value();
            root.Container.Resolve<Action>(
                StandardIoCStrategies.RegisterKey,
                $"{prefix}.Energy.Set",
                (Func<object?[], object>)(args => (Action)(() => ((Dictionary<string, int>)args[0]!)["energy"] = (int)args[1]!))).Value();
            root.Container.Resolve<Action>(
                StandardIoCStrategies.RegisterKey,
                $"{prefix}.Describe",
                (Func<object?[], object>)(args => string.Create(
                    CultureInfo.InvariantCulture,
                    $"{args[1]}:E={((Dictionary<string, int>)args[0]!)["energy"]}"))).Value();

            Dictionary<string, int> backingBag = new() { ["energy"] = 75 };
            ITelemetryProbeAdapter adapter = (ITelemetryProbeAdapter)root.Container
                .Resolve<object>(StandardIoCStrategies.AdapterKey, typeof(ITelemetryProbeAdapter), backingBag)
                .Value;
            adapter.Energy = 99;
            adapterText = adapter.Describe("Probe");

            MacroBattleCommand iocMacro = root.Container.Resolve<MacroBattleCommand>(
                StandardIoCStrategies.MacroCommandKey,
                probeShipId,
                (IReadOnlyList<string>)["Commands.RotateLeft", "Commands.Move"]).Value;
            macroSteps = iocMacro.Commands.Count;
        }
        finally
        {
            _ = root.Container.SetCurrentScope(prevForAdapter);
        }

        // 6. MacroBuilder (LSP Composite Builder without Build() in interface, PRAC05, LEC07)
        FleetCompositionBuilder b1 = new();
        FleetCompositionBuilder b2 = new();
        MacroFleetCompositionBuilder macroBuilder = new([b1, b2]);
        _ = macroBuilder
            .ForFleet(FleetId.New(), PlayerId.New())
            .WithinBounds(SpaceBattleCompositionRoot.StandardArenaBounds);

        string summary = string.Create(
            CultureInfo.InvariantCulture,
            $"HotReload v{versionBefore}->v{versionAfter} (moveCost={resolvedMoveCost}) | ScopedRestore={restoredScope} | BridgeStopO(1)={bridgeStoppedO1} | TxRollback={rolledBack} (fuel={valueAfterRollback}) | DynamicAdapter='{adapterText}' | IoCMacro={macroSteps} steps | MacroBuilder={macroBuilder.BuilderCount} builders");

        return new CoursePatternsReport(
            versionBefore,
            versionAfter,
            resolvedMoveCost,
            restoredScope,
            bridgeStoppedO1,
            rolledBack,
            valueAfterRollback,
            adapterText,
            macroBuilder.BuilderCount,
            macroSteps,
            summary);
    }

    private sealed class MutatingStateCommand(
        ShipId shipId,
        TransactionalStateStore<int> store,
        RuleStateKey key,
        int newValue,
        bool shouldFail) : IBattleCommand
    {
        public ShipId ShipId => shipId;

        public string CommandType => "Test.TransactionalStep";

        public DomainResult Execute(IBattleCommandContext context)
        {
            _ = store.SetValue(key, newValue);
            return shouldFail
                ? DomainResult.Failure("Tx.StepFailed", "Simulated second-step failure to trigger store journal rollback.")
                : DomainResult.Success();
        }
    }

    private sealed class RecordingStubContext : IBattleCommandContext
    {
        public int MoveCalls { get; private set; }

        public DomainResult MoveShip(ShipId shipId)
        {
            MoveCalls++;
            return DomainResult.Success();
        }

        public DomainResult RotateShip(ShipId shipId, RotationDirection direction, int steps)
        {
            return DomainResult.Success();
        }

        public DomainResult LaunchMissile(ShipId shipId, WeaponTypeId weaponTypeId)
        {
            return DomainResult.Success();
        }
    }
}
