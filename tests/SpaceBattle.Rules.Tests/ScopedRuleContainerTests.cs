using System.Diagnostics.CodeAnalysis;

using SpaceBattle.BattleCore.Abstractions;
using SpaceBattle.BattleCore.Catalogs;
using SpaceBattle.BattleCore.Commands;
using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;
using SpaceBattle.Rules.Scoping;

namespace SpaceBattle.Rules.Tests;

public sealed class ScopedRuleContainerTests
{
    [Fact]
    public void FourLevelScopeHierarchy_WithHotSwapProxy_ShouldPerformCopyOnWriteHotReload_PRAC04()
    {
        // Level 4: Thread-safe system root scope
        ConcurrentRuleScope root = new(" system-root ");
        root.Register("System.Version", static _ => "1.0.0");
        Assert.Equal("system-root", root.Name);
        Assert.Null(root.Parent);

        // Level 3: Shared game rules v1 (non-thread-safe Dictionary, read-only during gameplay)
        DictionaryRuleScope sharedV1 = new("shared-v1", parent: root);
        sharedV1.Register("Rule.MoveCost", static _ => 1);
        sharedV1.Register("Rule.Label", static args => $"v1:{args[0]}");
        Assert.Equal("shared-v1", sharedV1.Name);
        Assert.Same(root, sharedV1.Parent);

        // Level 2: Lock-free intermediary proxy scope
        HotSwapProxyRuleScope proxy = new(" shared-proxy ", sharedV1);
        Assert.Equal("shared-proxy", proxy.Name);
        Assert.Same(sharedV1, proxy.Parent);
        Assert.False(proxy.TryGetFactory("Rule.MoveCost", out _));

        // Level 1: Per-game scopes pointing to the proxy
        DictionaryRuleScope game1Scope = new("game-1", parent: proxy);
        game1Scope.Register("Rule.MoveCost", static _ => 5); // game-1 overrides move cost

        DictionaryRuleScope game2Scope = new("game-2", parent: proxy); // game-2 inherits shared rules

        using ScopedRuleContainer container = new(root);
        Assert.Same(root, container.RootScope);
        Assert.Same(root, container.CurrentScope);

        // Verify game-1 sees its override + root, while game-2 sees sharedV1 + root
        _ = container.SetCurrentScope(game1Scope);
        Assert.Equal(5, container.Resolve<int>("Rule.MoveCost").Value);
        Assert.Equal("v1:ok", container.Resolve<string>("Rule.Label", "ok").Value);
        Assert.Equal("1.0.0", container.Resolve<string>("System.Version").Value);

        _ = container.SetCurrentScope(game2Scope);
        Assert.Equal(1, container.Resolve<int>("Rule.MoveCost").Value);
        Assert.Equal("v1:ok", container.Resolve<string>("Rule.Label", "ok").Value);

        // Copy-on-Write hot reload: prepare sharedV2 offline, then atomically swap proxy target
        DictionaryRuleScope sharedV2 = sharedV1.CloneWith("shared-v2", static next =>
        {
            next.Register("Rule.MoveCost", static _ => 3);
            next.Register("Rule.Label", static args => $"v2:{args[0]}");
        });
        proxy.SwapTarget(sharedV2);

        // game-2 immediately observes v2; game-1 keeps its local override (5) but gets v2 label!
        Assert.Equal(3, container.Resolve<int>("Rule.MoveCost").Value);
        Assert.Equal("v2:hot", container.Resolve<string>("Rule.Label", "hot").Value);

        _ = container.SetCurrentScope(game1Scope);
        Assert.Equal(5, container.Resolve<int>("Rule.MoveCost").Value);
        Assert.Equal("v2:hot", container.Resolve<string>("Rule.Label", "hot").Value);
    }

    [Fact]
    public void ReadOnlyRuleScope_ShouldBeImmutableFrozenAndSafeBehindHotSwapProxy()
    {
        ConcurrentRuleScope root = new("root");
        root.Register("System.Tag", static _ => "sys");

        Dictionary<string, Func<object?[], object>> rawFactories = new(StringComparer.Ordinal)
        {
            [" Rule.Cost "] = static _ => 2,
        };

        ReadOnlyRuleScope direct = new(" frozen-direct ", root, rawFactories);
        Assert.Equal("frozen-direct", direct.Name);
        Assert.Same(root, direct.Parent);
        Assert.IsNotAssignableFrom<IMutableRuleScope>(direct);
        Assert.True(direct.TryGetFactory("Rule.Cost", out Func<object?[], object>? costFactory));
        Assert.Equal(2, costFactory!([]));
        Assert.False(direct.TryGetFactory("Missing.Key", out _));

        // Validation guards on ReadOnlyRuleScope constructor
        Assert.Throws<ArgumentException>(() => new ReadOnlyRuleScope(" ", root, rawFactories));
        Assert.Throws<ArgumentNullException>(() => new ReadOnlyRuleScope("ok", root, null!));
        Assert.Throws<ArgumentException>(() => new ReadOnlyRuleScope(
            "ok",
            root,
            new Dictionary<string, Func<object?[], object>> { [" "] = static _ => 1 }));
        Assert.Throws<ArgumentNullException>(() => new ReadOnlyRuleScope(
            "ok",
            root,
            new Dictionary<string, Func<object?[], object>> { ["k"] = null! }));

        // DictionaryRuleScope.ToReadOnly() default & custom name + HotSwapProxyRuleScope integration
        DictionaryRuleScope mutable = new("base-v1", root);
        mutable.Register("Rule.Cost", static _ => 4);

        ReadOnlyRuleScope frozenSameName = mutable.ToReadOnly();
        ReadOnlyRuleScope frozenRenamed = mutable.ToReadOnly("base-v1-frozen");
        Assert.Throws<ArgumentException>(() => mutable.ToReadOnly(" "));
        Assert.Equal("base-v1", frozenSameName.Name);
        Assert.Equal("base-v1-frozen", frozenRenamed.Name);
        Assert.Same(root, frozenSameName.Parent);

        // Mutating the source DictionaryRuleScope later does NOT affect the frozen snapshot
        mutable.Register("Rule.Cost", static _ => 99);
        Assert.True(frozenSameName.TryGetFactory("Rule.Cost", out Func<object?[], object>? frozenFactory));
        Assert.Equal(4, frozenFactory!([]));

        HotSwapProxyRuleScope proxy = new("hot-proxy", frozenSameName);
        using ScopedRuleContainer container = new(root);
        StandardIoCStrategies.RegisterInto(root, container);
        _ = container.SetCurrentScope(proxy);
        Assert.Equal(4, container.Resolve<int>("Rule.Cost").Value);
        Assert.Equal("sys", container.Resolve<string>("System.Tag").Value);

        // IoC.Register must reject mutating ReadOnlyRuleScope
        _ = container.SetCurrentScope(frozenSameName);
        Action registerAttempt = container.Resolve<Action>(
            StandardIoCStrategies.RegisterKey,
            "Rule.Injected",
            (Func<object?[], object>)(static _ => 1)).Value;
        Assert.Throws<InvalidOperationException>(registerAttempt);
    }

    [Fact]
    public async Task ScopedBattleCommand_ShouldSwitchScopeTransparentlyRestoreOnFaultAndIsolateThreads()
    {
        ConcurrentRuleScope root = new("root");
        root.Register("Mode", static _ => "root");

        DictionaryRuleScope scopeA = new("game-a", root);
        scopeA.Register("Mode", static _ => "game-a");

        DictionaryRuleScope scopeB = new("game-b", root);
        scopeB.Register("Mode", static _ => "game-b");

        using ScopedRuleContainer container = new(root);
        ShipId shipId = ShipId.New();

        string? observedInsideA = null;
        IBattleCommand captureA = new DelegateCommand(shipId, "Test.Capture", _ =>
        {
            observedInsideA = container.Resolve<string>("Mode").Value;
            return DomainResult.Success();
        });

        ScopedBattleCommand wrappedA = new(captureA, container, scopeA);
        Assert.Equal(shipId, wrappedA.ShipId);
        Assert.Equal("Test.Capture", wrappedA.CommandType);
        Assert.Throws<ArgumentNullException>(() => wrappedA.Execute(null!));

        DummyCommandContext dummyContext = new();
        Assert.True(wrappedA.Execute(dummyContext).IsSuccess);
        Assert.Equal("game-a", observedInsideA);
        Assert.Same(root, container.CurrentScope);

        // Scope must still be restored if the wrapped command throws
        IBattleCommand throwingInner = new DelegateCommand(shipId, "Test.Throw", _ =>
            throw new InvalidOperationException("Boom"));
        ScopedBattleCommand wrappedThrow = new(throwingInner, container, scopeA);
        Assert.Throws<InvalidOperationException>(() => wrappedThrow.Execute(dummyContext));
        Assert.Same(root, container.CurrentScope);

        // Verify ThreadLocal isolation across two concurrent threads
        Task<string> taskA = Task.Run(() =>
        {
            string observed = string.Empty;
            ScopedBattleCommand cmd = new(
                new DelegateCommand(shipId, "Test.A", _ =>
                {
                    observed = container.Resolve<string>("Mode").Value;
                    return DomainResult.Success();
                }),
                container,
                scopeA);
            _ = cmd.Execute(dummyContext);
            return observed;
        });

        Task<string> taskB = Task.Run(() =>
        {
            string observed = string.Empty;
            ScopedBattleCommand cmd = new(
                new DelegateCommand(shipId, "Test.B", _ =>
                {
                    observed = container.Resolve<string>("Mode").Value;
                    return DomainResult.Success();
                }),
                container,
                scopeB);
            _ = cmd.Execute(dummyContext);
            return observed;
        });

        string[] results = await Task.WhenAll(taskA, taskB);
        Assert.Equal(["game-a", "game-b"], results);
    }

    [Fact]
    public async Task ScopesAndContainer_ShouldValidateAllErrorAndGuardBranches()
    {
        Assert.Throws<ArgumentException>(() => new DictionaryRuleScope(" "));
        Assert.Throws<ArgumentException>(() => new ConcurrentRuleScope(" "));

        DictionaryRuleScope dict = new("dict");
        Assert.Throws<ArgumentException>(() => dict.Register(" ", static _ => 1));
        Assert.Throws<ArgumentNullException>(() => dict.Register("k", null!));
        Assert.Throws<ArgumentNullException>(() => dict.CloneWith("c", null!));

        ConcurrentRuleScope concurrent = new("root");
        Assert.Throws<ArgumentException>(() => concurrent.Register(" ", static _ => 1));
        Assert.Throws<ArgumentNullException>(() => concurrent.Register("k", null!));

        Assert.Throws<ArgumentException>(() => new HotSwapProxyRuleScope(" ", dict));
        Assert.Throws<ArgumentNullException>(() => new HotSwapProxyRuleScope("proxy", null!));

        HotSwapProxyRuleScope proxy = new("proxy", dict);
        Assert.Throws<ArgumentNullException>(() => proxy.SwapTarget(null!));
        Assert.Throws<ArgumentException>(() => proxy.SwapTarget(proxy));

        // Indirect cycle through descendant scope and pre-existing cycle in candidate target
        DictionaryRuleScope descendant = new("descendant", parent: proxy);
        Assert.Throws<ArgumentException>(() => proxy.SwapTarget(descendant));

        MutableParentScope cyclicA = new("cyclic-a");
        MutableParentScope cyclicB = new("cyclic-b") { Parent = cyclicA };
        cyclicA.Parent = cyclicB;
        Assert.Throws<ArgumentException>(() => proxy.SwapTarget(cyclicA));

        // Concurrent opposing SwapTarget(p1->p2 / p2->p1) never forms a cycle.
        for (int iteration = 0; iteration < 200; iteration++)
        {
            HotSwapProxyRuleScope p1 = new("p1", dict);
            HotSwapProxyRuleScope p2 = new("p2", dict);
            using Barrier swapBarrier = new(2);
            Task<bool> s1 = Task.Run(() =>
            {
                swapBarrier.SignalAndWait();
                try
                {
                    p1.SwapTarget(p2);
                    return true;
                }
                catch (ArgumentException)
                {
                    return false;
                }
            });
            Task<bool> s2 = Task.Run(() =>
            {
                swapBarrier.SignalAndWait();
                try
                {
                    p2.SwapTarget(p1);
                    return true;
                }
                catch (ArgumentException)
                {
                    return false;
                }
            });
            bool[] swapResults = await Task.WhenAll(s1, s2);
            Assert.Equal(1, swapResults.Count(static ok => ok));
        }

        Assert.Throws<ArgumentNullException>(() => new ScopedRuleContainer(null!));

        using ScopedRuleContainer container = new(concurrent);
        Assert.Throws<ArgumentNullException>(() => container.SetCurrentScope(null!));

        concurrent.Register("IntKey", static _ => 42);
        concurrent.Register("NullKey", static _ => null!);

        Assert.Equal("RuleScope.EmptyKey", container.Resolve<int>("   ").Error!.Code);
        Assert.Equal("RuleScope.DependencyNotFound", container.Resolve<int>("Missing").Error!.Code);
        Assert.Equal("RuleScope.TypeMismatch", container.Resolve<string>("IntKey").Error!.Code);
        Assert.Equal("RuleScope.TypeMismatch", container.Resolve<string>("NullKey").Error!.Code);

        // Defensive cycle detection in Resolve against cyclic IRuleScope graphs
        _ = container.SetCurrentScope(cyclicA);
        Assert.Equal("RuleScope.CycleDetected", container.Resolve<int>("Missing").Error!.Code);
        _ = container.SetCurrentScope(concurrent);

        MoveShipCommand move = MoveShipCommand.Create(ShipId.New()).Value;
        Assert.Throws<ArgumentNullException>(() => new ScopedBattleCommand(null!, container, dict));
        Assert.Throws<ArgumentNullException>(() => new ScopedBattleCommand(move, null!, dict));
        Assert.Throws<ArgumentNullException>(() => new ScopedBattleCommand(move, container, null!));
    }

    public interface ISampleDynamicTarget
    {
        int Speed { get; set; }

        void Reset();

        string Format(string label, int factor);
    }

    [Fact]
    public void DynamicAdapterGenerator_And_StandardIoCStrategies_ShouldSupportFullPracticeWorkflowAndGuards()
    {
        ConcurrentRuleScope rootScope = new("Root");
        using ScopedRuleContainer container = new(rootScope);

        Assert.Throws<ArgumentNullException>(() => StandardIoCStrategies.RegisterInto(null!, container));
        Assert.Throws<ArgumentNullException>(() => StandardIoCStrategies.RegisterInto(rootScope, null!));
        StandardIoCStrategies.RegisterInto(rootScope, container);

        // Guard tests for DynamicAdapterGenerator
        Assert.Throws<ArgumentNullException>(() => DynamicAdapterGenerator.Create(null!, container, new object()));
        Assert.Throws<ArgumentNullException>(() => DynamicAdapterGenerator.Create<ISampleDynamicTarget>(null!, new object()));
        Assert.Throws<ArgumentNullException>(() => DynamicAdapterGenerator.Create<ISampleDynamicTarget>(container, null!));
        Assert.Throws<ArgumentException>(() => DynamicAdapterGenerator.Create<string>(container, new object()));

        // Guard tests for StandardIoCStrategies invalid arguments
        Assert.Throws<ArgumentException>(() => container.Resolve<Action>(StandardIoCStrategies.RegisterKey, "only-key"));
        Assert.Throws<ArgumentException>(() => container.Resolve<Action>(StandardIoCStrategies.RegisterKey, 123, (Func<object?[], object>)(_ => 1)));
        Assert.Throws<ArgumentException>(() => container.Resolve<Action>(StandardIoCStrategies.RegisterKey, "k", "not-func"));
        Assert.Throws<ArgumentException>(() => container.Resolve<DictionaryRuleScope>(StandardIoCStrategies.ScopesNewKey));
        Assert.Throws<ArgumentException>(() => container.Resolve<DictionaryRuleScope>(StandardIoCStrategies.ScopesNewKey, 999));
        Assert.Throws<ArgumentException>(() => container.Resolve<Action>(StandardIoCStrategies.ScopesCurrentSetKey));
        Assert.Throws<ArgumentException>(() => container.Resolve<Action>(StandardIoCStrategies.ScopesCurrentSetKey, "not-scope"));
        Assert.Throws<ArgumentException>(() => container.Resolve<object>(StandardIoCStrategies.AdapterKey, typeof(ISampleDynamicTarget)));
        Assert.Throws<ArgumentException>(() => container.Resolve<object>(StandardIoCStrategies.AdapterKey, "not-type", new object()));
        Assert.Throws<ArgumentException>(() => container.Resolve<object>(StandardIoCStrategies.AdapterKey, typeof(ISampleDynamicTarget), null));
        Assert.Throws<ArgumentException>(() => container.Resolve<MacroBattleCommand>(StandardIoCStrategies.MacroCommandKey, ShipId.New()));
        Assert.Throws<ArgumentException>(() => container.Resolve<MacroBattleCommand>(StandardIoCStrategies.MacroCommandKey, "not-ship", (IReadOnlyList<string>)["A"]));
        Assert.Throws<ArgumentException>(() => container.Resolve<MacroBattleCommand>(StandardIoCStrategies.MacroCommandKey, ShipId.New(), "not-list"));

        // Scopes.Current, Scopes.New (implicit & explicit parent), Scopes.Current.Set
        Assert.Same(rootScope, container.Resolve<IRuleScope>(StandardIoCStrategies.ScopesCurrentKey).Value);
        DictionaryRuleScope childScope = container.Resolve<DictionaryRuleScope>(StandardIoCStrategies.ScopesNewKey, "ChildScope").Value;
        Assert.Same(rootScope, childScope.Parent);
        DictionaryRuleScope explicitParentScope = container.Resolve<DictionaryRuleScope>(StandardIoCStrategies.ScopesNewKey, "GrandChild", childScope).Value;
        Assert.Same(childScope, explicitParentScope.Parent);

        // Read-only HotSwapProxyRuleScope rejects IoC.Register
        HotSwapProxyRuleScope readOnlyProxy = new("ReadOnlyProxy", rootScope);
        container.Resolve<Action>(StandardIoCStrategies.ScopesCurrentSetKey, readOnlyProxy).Value();
        Action badReg = container.Resolve<Action>(StandardIoCStrategies.RegisterKey, "X", (Func<object?[], object>)(_ => 1)).Value;
        Assert.Throws<InvalidOperationException>(badReg);

        // Switch to mutable childScope and register Adapter strategies + command factories via IoC.Register
        container.Resolve<Action>(StandardIoCStrategies.ScopesCurrentSetKey, childScope).Value();
        Assert.Same(childScope, container.Resolve<IRuleScope>(StandardIoCStrategies.ScopesCurrentKey).Value);

        string ifacePrefix = typeof(ISampleDynamicTarget).FullName!;
        Dictionary<string, int> bag = new() { ["speed"] = 10 };

        // Unregistered adapter getter throws descriptive InvalidOperationException
        ISampleDynamicTarget unconfiguredAdapter = DynamicAdapterGenerator.Create<ISampleDynamicTarget>(container, bag);
        Assert.Throws<InvalidOperationException>(() => _ = unconfiguredAdapter.Speed);

        container.Resolve<Action>(
            StandardIoCStrategies.RegisterKey,
            $"{ifacePrefix}.Speed",
            (Func<object?[], object>)(args => ((Dictionary<string, int>)args[0]!)["speed"])).Value();
        container.Resolve<Action>(
            StandardIoCStrategies.RegisterKey,
            $"{ifacePrefix}.Speed.Set",
            (Func<object?[], object>)(args => (Action)(() => ((Dictionary<string, int>)args[0]!)["speed"] = (int)args[1]!))).Value();
        container.Resolve<Action>(
            StandardIoCStrategies.RegisterKey,
            $"{ifacePrefix}.Reset",
            (Func<object?[], object>)(args => (Action)(() => ((Dictionary<string, int>)args[0]!)["speed"] = 0))).Value();
        container.Resolve<Action>(
            StandardIoCStrategies.RegisterKey,
            $"{ifacePrefix}.Format",
            (Func<object?[], object>)(args => $"{args[1]}:{((Dictionary<string, int>)args[0]!)["speed"] * (int)args[2]!}")).Value();

        ISampleDynamicTarget adapter = (ISampleDynamicTarget)container
            .Resolve<object>(StandardIoCStrategies.AdapterKey, typeof(ISampleDynamicTarget), bag)
            .Value;
        Assert.Equal(10, adapter.Speed);
        adapter.Speed = 25;
        Assert.Equal(25, adapter.Speed);
        Assert.Equal("V:50", adapter.Format("V", 2));
        adapter.Reset();
        Assert.Equal(0, adapter.Speed);

        // Parameterized IoC Commands.Macro assembly + error branches
        ShipId shipId = ShipId.New();
        container.Resolve<Action>(
            StandardIoCStrategies.RegisterKey,
            "Cmd.Move",
            (Func<object?[], object>)(args => MoveShipCommand.Create((ShipId)args[0]!).Value)).Value();
        container.Resolve<Action>(
            StandardIoCStrategies.RegisterKey,
            "Cmd.Turn",
            (Func<object?[], object>)(args => RotateShipCommand.Create((ShipId)args[0]!, RotationDirection.Clockwise, 1).Value)).Value();

        MacroBattleCommand macro = container.Resolve<MacroBattleCommand>(
            StandardIoCStrategies.MacroCommandKey,
            shipId,
            (IReadOnlyList<string>)["Cmd.Turn", "Cmd.Move"]).Value;
        Assert.Equal(2, macro.Commands.Count);

        Assert.Throws<InvalidOperationException>(() =>
            container.Resolve<MacroBattleCommand>(StandardIoCStrategies.MacroCommandKey, shipId, (IReadOnlyList<string>)["Cmd.Missing"]));
        Assert.Throws<InvalidOperationException>(() =>
            container.Resolve<MacroBattleCommand>(StandardIoCStrategies.MacroCommandKey, shipId, (IReadOnlyList<string>)[]));
    }

    private sealed class DelegateCommand(
        ShipId shipId,
        string commandType,
        Func<IBattleCommandContext, DomainResult> action) : IBattleCommand
    {
        public ShipId ShipId { get; } = shipId;

        public string CommandType { get; } = commandType;

        public DomainResult Execute(IBattleCommandContext context)
        {
            return action(context);
        }
    }

    private sealed class DummyCommandContext : IBattleCommandContext
    {
        public DomainResult MoveShip(ShipId shipId)
        {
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

    private sealed class MutableParentScope(string name) : IRuleScope
    {
        public string Name { get; } = name;

        public IRuleScope? Parent { get; set; }

        public bool TryGetFactory(string key, [NotNullWhen(true)] out Func<object?[], object>? factory)
        {
            factory = null;
            return false;
        }
    }
}
