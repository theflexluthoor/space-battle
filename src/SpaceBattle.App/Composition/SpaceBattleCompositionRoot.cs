using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;

using SpaceBattle.App.Bots;
using SpaceBattle.App.Endpoint;
using SpaceBattle.App.Events;
using SpaceBattle.BattleCore.Abstractions;
using SpaceBattle.BattleCore.Catalogs;
using SpaceBattle.BattleCore.Commands;
using SpaceBattle.BattleCore.Damage;
using SpaceBattle.BattleCore.Entities;
using SpaceBattle.BattleCore.Execution;
using SpaceBattle.BattleCore.Extensions;
using SpaceBattle.BattleCore.Policies;
using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.BattleCore.Session;
using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;
using SpaceBattle.Rules.Bus;
using SpaceBattle.Rules.Commands;
using SpaceBattle.Rules.Meteorites;
using SpaceBattle.Rules.Refueling;
using SpaceBattle.Rules.Resources;
using SpaceBattle.Rules.Scoping;
using SpaceBattle.Rules.Transactions;
using SpaceBattle.Tournament.Analytics;
using SpaceBattle.Tournament.Leaderboard;
using SpaceBattle.Tournament.Persistence;
using SpaceBattle.Tournament.RatingSystem;
using SpaceBattle.Tournament.Services;

namespace SpaceBattle.App.Composition;

/// <summary>
/// Immutable per-ship resource levels captured on the owning <see cref="BattleWorker"/> thread.
/// </summary>
public readonly record struct ShipResourceSnapshot(int Fuel, int FuelCapacity, int Ammo, int AmmoCapacity);

/// <summary>
/// Immutable Thread-Confined snapshot of Context 4 rule plugins published atomically at <see cref="TickPhase.TickEnd"/>.
/// Eliminates cross-thread reads of mutable <see cref="RuleBus"/>, registries, and clusters from UI/HTTP threads.
/// </summary>
public sealed record RuleTelemetrySnapshot(
    int TickNumber,
    ImmutableDictionary<ShipId, ShipResourceSnapshot> ResourcesByShip,
    CosmicHazardsRadar Hazards,
    RefuelingServiceMonitor Refuelers,
    int TotalRuleLogEntries,
    IReadOnlyList<RuleExecutionLogEntry> RecentRuleLogs,
    IReadOnlyList<RulePluginDescriptor> AttachedPlugins);

/// <summary>
/// Read-only Context 4 plugin executing on the session's <see cref="BattleWorker"/> thread at <see cref="TickPhase.TickEnd"/>
/// to publish an immutable <see cref="RuleTelemetrySnapshot"/> via <see cref="Volatile.Write{T}(ref T, T)"/>.
/// </summary>
public sealed class RuleTelemetryObserverPlugin : IRulePlugin, ITickPhaseHook
{
    public const int ObserverPriority = 1000;

    public static readonly RuleId ObserverRuleId = RuleId.Create("app.telemetry-observer");

    private readonly IShipFuelRegistry _fuelRegistry;
    private readonly IShipAmmoRegistry _ammoRegistry;
    private readonly MeteoriteRulePlugin _meteoritePlugin;
    private readonly RefuelerRulePlugin _refuelerPlugin;
    private readonly int _logCaptureIntervalTicks;
    private readonly bool _trimRuleBusLog;
    private RuleBus? _ruleBus;
    private RuleTelemetrySnapshot? _latestSnapshot;
    private int _accumulatedLogEntries;
    private IReadOnlyList<RuleExecutionLogEntry> _lastRecentLogs = [];
    private IReadOnlyList<RulePluginDescriptor> _attachedPlugins = [];

    public RuleTelemetryObserverPlugin(
        IShipFuelRegistry fuelRegistry,
        IShipAmmoRegistry ammoRegistry,
        MeteoriteRulePlugin meteoritePlugin,
        RefuelerRulePlugin refuelerPlugin,
        int logCaptureIntervalTicks = 1,
        bool trimRuleBusLog = false)
    {
        ArgumentNullException.ThrowIfNull(fuelRegistry);
        ArgumentNullException.ThrowIfNull(ammoRegistry);
        ArgumentNullException.ThrowIfNull(meteoritePlugin);
        ArgumentNullException.ThrowIfNull(refuelerPlugin);

        _fuelRegistry = fuelRegistry;
        _ammoRegistry = ammoRegistry;
        _meteoritePlugin = meteoritePlugin;
        _refuelerPlugin = refuelerPlugin;
        _logCaptureIntervalTicks = Math.Max(1, logCaptureIntervalTicks);
        _trimRuleBusLog = trimRuleBusLog;
    }

    public RuleId Id => ObserverRuleId;

    public int Priority => ObserverPriority;

    public IBattleActionInterceptor? ActionInterceptor => null;

    public ITickPhaseHook TickPhaseHook => this;

    public RuleTelemetrySnapshot? LatestSnapshot => Volatile.Read(ref _latestSnapshot);

    public void AttachRuleBusAndCaptureInitial(RuleBus ruleBus)
    {
        ArgumentNullException.ThrowIfNull(ruleBus);
        _ruleBus = ruleBus;
        _attachedPlugins = ruleBus.CaptureExecutionLog().AttachedPlugins;
        CaptureAndPublish(tickNumber: 0);
    }

    public void OnTickPhase(ITickPhaseContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Phase == TickPhase.TickEnd)
        {
            CaptureAndPublish(context.TickNumber);
        }
    }

    private void CaptureAndPublish(int tickNumber)
    {
        ImmutableDictionary<ShipId, ShipResourceSnapshot>.Builder resources =
            ImmutableDictionary.CreateBuilder<ShipId, ShipResourceSnapshot>();

        IReadOnlyList<ShipFuelTank> tanks = _fuelRegistry.GetAll();
        for (int index = 0; index < tanks.Count; index++)
        {
            ShipFuelTank tank = tanks[index];
            int ammo = 0;
            int ammoCap = 0;
            if (_ammoRegistry.TryGet(tank.ShipId, out ShipAmmoBay? bay))
            {
                ammo = bay.Count;
                ammoCap = bay.Capacity;
            }

            resources[tank.ShipId] = new ShipResourceSnapshot(tank.Balance, tank.Capacity, ammo, ammoCap);
        }

        CosmicHazardsRadar hazards = _meteoritePlugin.CaptureRadar(tickNumber);
        RefuelingServiceMonitor refuelers = _refuelerPlugin.CaptureMonitor(tickNumber);

        int totalLogEntries = _accumulatedLogEntries;
        IReadOnlyList<RuleExecutionLogEntry> recentLogs = _lastRecentLogs;
        bool shouldCaptureLogs = _ruleBus is not null
            && (tickNumber == 1 || (tickNumber > 0 && tickNumber % _logCaptureIntervalTicks == 0));
        if (shouldCaptureLogs && _ruleBus is not null)
        {
            RuleBusExecutionLog log = _ruleBus.CaptureExecutionLog();
            if (_trimRuleBusLog)
            {
                _accumulatedLogEntries += log.Entries.Count;
                totalLogEntries = _accumulatedLogEntries;
            }
            else
            {
                _accumulatedLogEntries = log.Entries.Count;
                totalLogEntries = _accumulatedLogEntries;
            }

            int takeCount = Math.Min(8, log.Entries.Count);
            if (takeCount > 0)
            {
                RuleExecutionLogEntry[] tail = new RuleExecutionLogEntry[takeCount];
                int start = log.Entries.Count - takeCount;
                for (int i = 0; i < takeCount; i++)
                {
                    tail[i] = log.Entries[start + i];
                }

                recentLogs = Array.AsReadOnly(tail);
                _lastRecentLogs = recentLogs;
            }

            if (_trimRuleBusLog)
            {
                if (log.Entries.Count > 0)
                {
                    _ruleBus.ClearExecutionLog();
                }

                _ruleBus.ClearDomainEvents();
            }
        }

        RuleTelemetrySnapshot snapshot = new(
            tickNumber,
            resources.ToImmutable(),
            hazards,
            refuelers,
            totalLogEntries,
            recentLogs,
            _attachedPlugins);
        Volatile.Write(ref _latestSnapshot, snapshot);
    }
}

/// <summary>
/// Thread-safe read-only facade exposing immutable <see cref="RuleTelemetrySnapshot"/> produced on the worker thread.
/// </summary>
public sealed class BattleRuleTelemetryBundle
{
    private readonly RuleTelemetryObserverPlugin _observer;

    public BattleRuleTelemetryBundle(
        RuleBus ruleBus,
        RuleTelemetryObserverPlugin observer,
        double refuelerDockingRadius)
    {
        ArgumentNullException.ThrowIfNull(ruleBus);
        ArgumentNullException.ThrowIfNull(observer);

        RuleBus = ruleBus;
        _observer = observer;
        RefuelerDockingRadius = refuelerDockingRadius;
    }

    public RuleBus RuleBus { get; }

    public double RefuelerDockingRadius { get; }

    public RuleTelemetrySnapshot? CaptureLatestSnapshot()
    {
        return _observer.LatestSnapshot;
    }
}

/// <summary>
/// Modular toggle set enabling individual Context 4 plugins on <see cref="RuleBus"/> (Flow 4.7, OCP).
/// </summary>
public readonly record struct RulePluginSelection(
    bool EnableFuel = true,
    bool EnableAmmo = true,
    bool EnableMeteorites = true,
    bool EnableRefueler = true)
{
    public static RulePluginSelection All => new(true, true, true, true);

    public static RulePluginSelection None => new(false, false, false, false);

    public bool AnyEnabled => EnableFuel || EnableAmmo || EnableMeteorites || EnableRefueler;
}

/// <summary>
/// Configurable gameplay options for the 60 FPS Real-Time Arena (Contexts 3 and 4).
/// </summary>
public sealed record RealTimeArenaOptions(
    string PlayerShipClass = "starfighter",
    string EnemyAiType = "ace",
    bool TwoVsTwo = false,
    bool FogOfWar = false,
    bool ArmorPiercing = false,
    bool RotateCostsFuel = true,
    RulePluginSelection? PluginSelection = null);

/// <summary>
/// Immutable blueprint describing a battle session's initial configuration for exact deterministic JSON restoration.
/// </summary>
public sealed record BattleSessionBlueprint(
    SessionId SessionId,
    FleetComposition FirstComposition,
    FleetComposition SecondComposition,
    Func<IBotCommandSource> FirstBotFactory,
    Func<IBotCommandSource> SecondBotFactory,
    bool WithRulePlugins,
    FuelConsumptionConfig? CustomFuelConfig = null,
    MeteoriteSpawnConfig? CustomMeteoriteConfig = null,
    RefuelerConfig? CustomRefuelerConfig = null,
    int LogCaptureIntervalTicks = 1,
    bool TrimRuleBusLog = false,
    RulePluginSelection? PluginSelection = null,
    SensorProfile? SensorProfile = null,
    DamageModelConfig? DamageModelConfig = null);

/// <summary>
/// Port storing session blueprints for IoC-driven JSON snapshot restoration (LEC05, DIP).
/// </summary>
public interface ISessionBlueprintRegistry
{
    void Register(BattleSessionBlueprint blueprint);

    bool TryGet(SessionId sessionId, [NotNullWhen(true)] out BattleSessionBlueprint? blueprint);

    void Unregister(SessionId sessionId);
}

/// <summary>
/// Thread-safe in-memory <see cref="ISessionBlueprintRegistry"/> implementation.
/// </summary>
public sealed class InMemorySessionBlueprintRegistry : ISessionBlueprintRegistry
{
    private readonly ConcurrentDictionary<SessionId, BattleSessionBlueprint> _blueprints = new();

    public void Register(BattleSessionBlueprint blueprint)
    {
        ArgumentNullException.ThrowIfNull(blueprint);
        _blueprints[blueprint.SessionId] = blueprint;
    }

    public bool TryGet(SessionId sessionId, [NotNullWhen(true)] out BattleSessionBlueprint? blueprint)
    {
        return _blueprints.TryGetValue(sessionId, out blueprint);
    }

    public void Unregister(SessionId sessionId)
    {
        _ = _blueprints.TryRemove(sessionId, out _);
    }
}

/// <summary>
/// Assembled battle arena setup ready to run directly or inside <see cref="BattleExecutionServer"/>.
/// </summary>
public sealed class AssembledBattleSetup
{
    public AssembledBattleSetup(
        BattleSession session,
        IReadOnlyDictionary<FleetId, QueuedBotCommandSource> fleetCommandSources,
        BattleRuleTelemetryBundle? ruleBundle,
        ShipId firstFlagshipId,
        ShipId secondFlagshipId,
        FleetId firstFleetId,
        FleetId secondFleetId,
        PlayerId firstPlayerId,
        PlayerId secondPlayerId,
        BattleSessionBlueprint blueprint,
        DictionaryRuleScope? sessionScope = null)
    {
        Session = session;
        FleetCommandSources = fleetCommandSources;
        RuleBundle = ruleBundle;
        FirstFlagshipId = firstFlagshipId;
        SecondFlagshipId = secondFlagshipId;
        FirstFleetId = firstFleetId;
        SecondFleetId = secondFleetId;
        FirstPlayerId = firstPlayerId;
        SecondPlayerId = secondPlayerId;
        Blueprint = blueprint;
        SessionScope = sessionScope;
    }

    public BattleSession Session { get; }

    public IReadOnlyDictionary<FleetId, QueuedBotCommandSource> FleetCommandSources { get; }

    public BattleRuleTelemetryBundle? RuleBundle { get; }

    public ShipId FirstFlagshipId { get; }

    public ShipId SecondFlagshipId { get; }

    public FleetId FirstFleetId { get; }

    public FleetId SecondFleetId { get; }

    public PlayerId FirstPlayerId { get; }

    public PlayerId SecondPlayerId { get; }

    public BattleSessionBlueprint Blueprint { get; }

    public DictionaryRuleScope? SessionScope { get; }
}

/// <summary>
/// Disposable lifetime handle cleaning up endpoint routing and active-battle tracking when a session finishes.
/// </summary>
public sealed class RoutedSessionHandle : IDisposable
{
    private readonly SessionMessageRouter _router;
    private readonly InMemoryActiveBattleChecker _activeBattleChecker;
    private readonly BattleExecutionServer? _server;
    private readonly SessionId _sessionId;
    private readonly PlayerId _firstPlayerId;
    private readonly PlayerId _secondPlayerId;
    private int _disposed;

    internal RoutedSessionHandle(
        BattleSessionExecutionProxy proxy,
        SessionMessageRouter router,
        InMemoryActiveBattleChecker activeBattleChecker,
        SessionId sessionId,
        PlayerId firstPlayerId,
        PlayerId secondPlayerId,
        BattleExecutionServer? server = null)
    {
        Proxy = proxy;
        _router = router;
        _activeBattleChecker = activeBattleChecker;
        _server = server;
        _sessionId = sessionId;
        _firstPlayerId = firstPlayerId;
        _secondPlayerId = secondPlayerId;
    }

    public BattleSessionExecutionProxy Proxy { get; }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _router.UnregisterRoute(_sessionId);
        _ = _server?.TryUnregisterSession(_sessionId);
        _activeBattleChecker.MarkBattleEnded(_firstPlayerId);
        _activeBattleChecker.MarkBattleEnded(_secondPlayerId);
    }
}

/// <summary>
/// Explicit Composition Root wiring Contexts 3, 4, 5, Execution Runtime, Endpoint, and Event Bus
/// through an instance-scoped <see cref="ScopedRuleContainer"/> (no GoF Singleton, no mutable static fields).
/// </summary>
public sealed class SpaceBattleCompositionRoot : IDisposable
{
    public const string SnapshotRestorerIoCKey = "Execution.SnapshotSessionRestorer";
    public const string RuleBundleFactoryIoCKey = "Rules.StandardBundleFactory";
    public const string EventBusIoCKey = "Events.IntegrationBus";
    public const string LeaderboardIoCKey = "Tournament.Leaderboard";
    public const string BlueprintRegistryIoCKey = "Execution.BlueprintRegistry";
    public const string DefaultFuelConfigIoCKey = "Rules.DefaultFuelConfig";
    public const string DefaultMeteoriteConfigIoCKey = "Rules.DefaultMeteoriteConfig";
    public const string DefaultRefuelerConfigIoCKey = "Rules.DefaultRefuelerConfig";

    public const int RealTimeDirectionsNumber = 48;

    public static readonly ShipClassId InterceptorClassId = ShipClassId.Create("interceptor");
    public static readonly ShipClassId CruiserClassId = ShipClassId.Create("cruiser");
    public static readonly ShipClassId StarfighterClassId = ShipClassId.Create("starfighter");
    public static readonly ShipClassId RtInterceptorClassId = ShipClassId.Create("rt-interceptor");
    public static readonly ShipClassId RtCruiserClassId = ShipClassId.Create("rt-cruiser");
    public static readonly WeaponTypeId PlasmaTorpedoId = WeaponTypeId.Create("plasma-torpedo");
    public static readonly WeaponTypeId PulseLaserId = WeaponTypeId.Create("pulse-laser");
    public static readonly WeaponTypeId RapidPlasmaId = WeaponTypeId.Create("rapid-plasma");
    public static readonly WeaponTypeId RtLaserId = WeaponTypeId.Create("rt-laser");
    public static readonly WeaponTypeId RtTorpedoId = WeaponTypeId.Create("rt-torpedo");
    public const double RealTimeFogVisionRadius = 64.0;
    public static readonly SectorBounds StandardArenaBounds = SectorBounds.Create(minX: 0.0, maxX: 100.0, minY: 0.0, maxY: 60.0).Value;
    public static readonly SectorBounds RealTimeArenaBounds = SectorBounds.Create(minX: 0.0, maxX: 192.0, minY: 0.0, maxY: 108.0).Value;

    private static readonly FrozenDictionary<string, ShipClassId> RealTimeClassMap =
        new Dictionary<string, ShipClassId>(StringComparer.OrdinalIgnoreCase)
        {
            ["interceptor"] = RtInterceptorClassId,
            ["rt-interceptor"] = RtInterceptorClassId,
            ["starfighter"] = StarfighterClassId,
            ["cruiser"] = RtCruiserClassId,
            ["rt-cruiser"] = RtCruiserClassId,
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenDictionary<string, Func<IBotCommandSource>> EnemyAiFactoryMap =
        new Dictionary<string, Func<IBotCommandSource>>(StringComparer.OrdinalIgnoreCase)
        {
            ["ace"] = static () => new ArenaAceBot(RapidPlasmaId, weaponCooldownTicks: 4),
            ["hunter"] = static () => new HunterBot(RtTorpedoId),
            ["kiter"] = static () => new KiterBot(RtLaserId),
            ["sniper"] = static () => new SniperBot(RtLaserId),
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    private readonly ConcurrentRuleScope _rootScope;
    private readonly ReadOnlyRuleScope _initialBaseRulesScope;
    private readonly HotSwapProxyRuleScope _hotSwapScope;
    private readonly Lock _hotSwapLock = new();
    private readonly ShipClass _interceptorClass;
    private readonly ShipClass _cruiserClass;
    private readonly ShipClass _starfighterClass;
    private readonly ConcurrentDictionary<PlayerId, string> _playerCallsigns = new();
    private IDisposable? _tournamentSubscription;
    private int _seasonCounter = 1;
    private int _hotReloadVersion = 1;
    private int _disposed;

    public SpaceBattleCompositionRoot(
        TimeProvider? timeProvider = null,
        SeasonId? seasonId = null,
        int endpointRateLimitPerSecond = 2000)
    {
        TimeProvider = timeProvider ?? TimeProvider.System;
        SeasonId = seasonId ?? SeasonId.Create("2026-S1");

        ShipClassCatalog = new ShipClassCatalog(TimeProvider);
        WeaponCatalog = new WeaponCatalog(TimeProvider);

        _interceptorClass = ShipClassCatalog.RegisterAndPublish(ShipClass.Create(
            InterceptorClassId,
            "Valkyrie Interceptor",
            maxHull: 70,
            maxShield: 50,
            speed: 5.0,
            hitboxRadius: 3.0,
            baseFuelCapacity: 40,
            baseAmmoCapacity: 14).Value).Value;

        _cruiserClass = ShipClassCatalog.RegisterAndPublish(ShipClass.Create(
            CruiserClassId,
            "Aegis Cruiser",
            maxHull: 110,
            maxShield: 80,
            speed: 4.0,
            hitboxRadius: 3.8,
            baseFuelCapacity: 48,
            baseAmmoCapacity: 18).Value).Value;

        _starfighterClass = ShipClassCatalog.RegisterAndPublish(ShipClass.Create(
            StarfighterClassId,
            "Nova Starfighter",
            maxHull: 120,
            maxShield: 100,
            speed: 1.5,
            hitboxRadius: 3.4,
            baseFuelCapacity: 480,
            baseAmmoCapacity: 40).Value).Value;

        _ = ShipClassCatalog.RegisterAndPublish(ShipClass.Create(
            RtInterceptorClassId,
            "Valkyrie RT-Interceptor",
            maxHull: 85,
            maxShield: 65,
            speed: 2.05,
            hitboxRadius: 2.9,
            baseFuelCapacity: 380,
            baseAmmoCapacity: 32).Value);

        _ = ShipClassCatalog.RegisterAndPublish(ShipClass.Create(
            RtCruiserClassId,
            "Aegis RT-Cruiser",
            maxHull: 200,
            maxShield: 150,
            speed: 1.05,
            hitboxRadius: 4.1,
            baseFuelCapacity: 620,
            baseAmmoCapacity: 56).Value);

        _ = WeaponCatalog.RegisterAndPublish(WeaponType.Create(
            PlasmaTorpedoId,
            "Plasma Torpedo",
            damage: 32,
            missileSpeed: 10.0,
            blastRadius: 4.0,
            cooldownTicks: 2).Value);

        _ = WeaponCatalog.RegisterAndPublish(WeaponType.Create(
            PulseLaserId,
            "Pulse Laser",
            damage: 20,
            missileSpeed: 13.0,
            blastRadius: 3.0,
            cooldownTicks: 1).Value);

        _ = WeaponCatalog.RegisterAndPublish(WeaponType.Create(
            RapidPlasmaId,
            "Rapid Plasma",
            damage: 24,
            missileSpeed: 4.0,
            blastRadius: 3.4,
            cooldownTicks: 4).Value);

        _ = WeaponCatalog.RegisterAndPublish(WeaponType.Create(
            RtLaserId,
            "Pulse Laser (RT)",
            damage: 14,
            missileSpeed: 5.8,
            blastRadius: 2.6,
            cooldownTicks: 2).Value);

        _ = WeaponCatalog.RegisterAndPublish(WeaponType.Create(
            RtTorpedoId,
            "Heavy Torpedo (RT)",
            damage: 48,
            missileSpeed: 2.8,
            blastRadius: 4.6,
            cooldownTicks: 8).Value);

        // Context 5: Tournament services with deadlock-free synchronization proxies (HS-10, HS-11)
        ActiveBattleChecker = new InMemoryActiveBattleChecker();
        EventBus = new InMemoryIntegrationEventBus();

        // O(1) Session Router, Blueprint Registry & IoC Container (PRAC04, LEC05)
        SessionRouter = new SessionMessageRouter();
        BlueprintRegistry = new InMemorySessionBlueprintRegistry();
        RateLimiter = new SlidingWindowRateLimiter(endpointRateLimitPerSecond, TimeSpan.FromSeconds(1), TimeProvider);

        // 4-Level IoC Scope Hierarchy (PRAC04):
        // Level 1: ConcurrentRuleScope (root) -> Level 2: DictionaryRuleScope (base rules)
        // -> Level 3: HotSwapProxyRuleScope (atomic Copy-on-Write Hot Reload) -> Level 4: per-session DictionaryRuleScope.
        _rootScope = new ConcurrentRuleScope("RootCompositionScope");
        InitializeTournamentSeason(SeasonId);

        _rootScope.Register(EventBusIoCKey, _ => EventBus);
        _rootScope.Register(LeaderboardIoCKey, _ => Leaderboard);
        _rootScope.Register(BattleEndpointGateway.QueueResolverIoCKey, _ => SessionRouter);
        _rootScope.Register(BlueprintRegistryIoCKey, _ => BlueprintRegistry);
        _rootScope.Register(RuleBundleFactoryIoCKey, args => BuildRuleBundleFromIoC(args));
        _rootScope.Register(SnapshotRestorerIoCKey, _ => CreateSnapshotRestorerStrategy());
        _rootScope.Register("Commands.Move", static args => MoveShipCommand.Create((ShipId)args[0]!).Value);
        _rootScope.Register("Commands.RotateLeft", static args => RotateShipCommand.Create((ShipId)args[0]!, RotationDirection.CounterClockwise, 1).Value);
        _rootScope.Register("Commands.RotateRight", static args => RotateShipCommand.Create((ShipId)args[0]!, RotationDirection.Clockwise, 1).Value);

        DictionaryRuleScope initialBuilderScope = new("BaseGameRulesScope-v1", _rootScope);
        initialBuilderScope.Register(DefaultFuelConfigIoCKey, static _ => FuelConsumptionConfig.Standard);
        initialBuilderScope.Register(DefaultMeteoriteConfigIoCKey, static _ => MeteoriteSpawnConfig.Standard);
        initialBuilderScope.Register(DefaultRefuelerConfigIoCKey, static _ => RefuelerConfig.Standard);
        _initialBaseRulesScope = initialBuilderScope.ToReadOnly();

        _hotSwapScope = new HotSwapProxyRuleScope("HotReloadProxyScope", _initialBaseRulesScope);
        Container = new ScopedRuleContainer(_rootScope);
        StandardIoCStrategies.RegisterInto(_rootScope, Container);
        _ = Container.SetCurrentScope(_hotSwapScope);
    }

    public TimeProvider TimeProvider { get; }

    public SeasonId SeasonId { get; private set; }

    public ScopedRuleContainer Container { get; }

    public HotSwapProxyRuleScope HotSwapScope => _hotSwapScope;

    public int HotReloadVersion => Volatile.Read(ref _hotReloadVersion);

    public ShipClassCatalog ShipClassCatalog { get; }

    public WeaponCatalog WeaponCatalog { get; }

    public OrderedLockProfileRepositoryProxy ProfileRepository { get; private set; } = null!;

    public InMemoryProcessedSessionStore ProcessedSessionStore { get; private set; } = null!;

    public InMemoryActiveBattleChecker ActiveBattleChecker { get; }

    public InMemoryAnalyticsExporter AnalyticsExporter { get; private set; } = null!;

    public InMemoryLeaderboardEventSink LeaderboardEventSink { get; private set; } = null!;

    public DeadlockFreeLeaderboardProxy Leaderboard { get; private set; } = null!;

    public BattleSessionCompletedHandler RatingHandler { get; private set; } = null!;

    public PlayerDeactivationService DeactivationService { get; private set; } = null!;

    public InMemoryIntegrationEventBus EventBus { get; }

    public TournamentRatingAndLeaderboardConsumer TournamentConsumer { get; private set; } = null!;

    public SessionMessageRouter SessionRouter { get; }

    public InMemorySessionBlueprintRegistry BlueprintRegistry { get; }

    public IEndpointRateLimiter RateLimiter { get; }

    public SeasonId ResetTournamentSeason(SeasonId? nextSeasonId = null)
    {
        SeasonId resolvedSeason = nextSeasonId ?? SeasonId.Create(
            string.Format(System.Globalization.CultureInfo.InvariantCulture, "2026-S{0}", ++_seasonCounter));
        InitializeTournamentSeason(resolvedSeason);
        return resolvedSeason;
    }

    public DomainResult<SeasonFinalStandings> CloseSeasonAndPublishEvents()
    {
        return TournamentConsumer.CloseSeasonAndPublishEvents(TimeProvider.GetUtcNow());
    }

    private void InitializeTournamentSeason(SeasonId seasonId)
    {
        _tournamentSubscription?.Dispose();
        SeasonId = seasonId;

        InMemoryPlayerProfileRepository rawProfileRepo = new();
        ProfileRepository = new OrderedLockProfileRepositoryProxy(rawProfileRepo);
        ProcessedSessionStore = new InMemoryProcessedSessionStore();
        AnalyticsExporter = new InMemoryAnalyticsExporter();
        LeaderboardEventSink = new InMemoryLeaderboardEventSink();

        SeasonLeaderboard rawLeaderboard = SeasonLeaderboard.Create(SeasonId, TimeProvider.GetUtcNow()).Value;
        Leaderboard = new DeadlockFreeLeaderboardProxy(rawLeaderboard, AnalyticsExporter);

        RatingHandler = new BattleSessionCompletedHandler(
            ProfileRepository,
            ProcessedSessionStore,
            new EloRatingCalculator(EloRatingConfig.Default),
            new SlidingWindowAntiWinTradingPolicy(AntiWinTradingConfig.Default),
            TimeProvider);

        DeactivationService = new PlayerDeactivationService(ProfileRepository, ActiveBattleChecker, TimeProvider);
        TournamentConsumer = new TournamentRatingAndLeaderboardConsumer(
            RatingHandler,
            ProfileRepository,
            Leaderboard,
            ActiveBattleChecker,
            DeactivationService,
            LeaderboardEventSink);
        _tournamentSubscription = EventBus.Subscribe(TournamentConsumer);
    }

    public ShipClass InterceptorClass => _interceptorClass;

    public ShipClass CruiserClass => _cruiserClass;

    public ShipClass StarfighterClass => _starfighterClass;

    public BattleEndpointGateway CreateEndpointGateway(BattleExecutionServer server)
    {
        ArgumentNullException.ThrowIfNull(server);
        return new BattleEndpointGateway(Container, RateLimiter, new BattleExecutionServerShutdownAdapter(server));
    }

    public Func<GameExecutionSnapshot, RestoredBattleSessionRegistration> ResolveSnapshotRestorer()
    {
        return Container.Resolve<Func<GameExecutionSnapshot, RestoredBattleSessionRegistration>>(SnapshotRestorerIoCKey).Value;
    }

    public DictionaryRuleScope CreateSessionScope(SessionId sessionId)
    {
        return new DictionaryRuleScope($"Session-{sessionId.Value:N}", _hotSwapScope);
    }

    public PlayerId CreateNamedPlayerId(string callsign)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(callsign);
        string trimmed = callsign.Trim();

        // Deterministic cross-process SHA-256 GUID derivation (never randomized by .NET string hash).
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes($"SpaceBattle.Player:{trimmed}"));
        Span<byte> guidBytes = hash.AsSpan(0, 16);
        guidBytes[6] = (byte)((guidBytes[6] & 0x0F) | 0x50);
        guidBytes[8] = (byte)((guidBytes[8] & 0x3F) | 0x80);
        PlayerId id = PlayerId.From(new Guid(guidBytes));
        _playerCallsigns[id] = trimmed;
        return id;
    }

    public string ResolvePlayerCallsign(PlayerId playerId)
    {
        return _playerCallsigns.TryGetValue(playerId, out string? name)
            ? name
            : playerId.Value.ToString("N")[..8];
    }

    public AssembledBattleSetup CreateStandardDuelSetup(
        SessionId sessionId,
        int seed,
        int maxTicks,
        bool withRulePlugins,
        PlayerId? firstPlayerId = null,
        PlayerId? secondPlayerId = null,
        Func<IBotCommandSource>? firstBotFactory = null,
        Func<IBotCommandSource>? secondBotFactory = null,
        bool isRated = true,
        SectorBounds? arenaBounds = null,
        FleetId? firstFleetId = null,
        FleetId? secondFleetId = null,
        ShipId? firstFlagshipId = null,
        ShipId? secondFlagshipId = null)
    {
        SectorBounds bounds = arenaBounds ?? StandardArenaBounds;
        PlayerId p1 = firstPlayerId ?? CreateNamedPlayerId("alpha-cmdr");
        PlayerId p2 = secondPlayerId ?? CreateNamedPlayerId("omega-cmdr");
        FleetId f1 = firstFleetId ?? FleetId.From(CreateDeterministicGuid(seed, 1));
        FleetId f2 = secondFleetId ?? FleetId.From(CreateDeterministicGuid(seed, 2));
        ShipId s1 = firstFlagshipId ?? ShipId.From(CreateDeterministicGuid(seed, 11));
        ShipId s2 = secondFlagshipId ?? ShipId.From(CreateDeterministicGuid(seed, 12));
        ShipId s1Escort = ShipId.From(CreateDeterministicGuid(seed, 13));
        ShipId s2Escort = ShipId.From(CreateDeterministicGuid(seed, 14));

        FleetCompositionBuilder firstBuilder = new();
        _ = firstBuilder
            .ForFleet(f1, p1)
            .WithinBounds(bounds)
            .AddShip(
                s1,
                _cruiserClass,
                Vector2D.Create(bounds.MinX + (bounds.Width * 0.16), bounds.MinY + (bounds.Height * 0.42)).Value,
                DiscreteAngle.Create(0, DiscreteAngle.DefaultDirectionsNumber).Value)
            .AddShip(
                s1Escort,
                _interceptorClass,
                Vector2D.Create(bounds.MinX + (bounds.Width * 0.18), bounds.MinY + (bounds.Height * 0.68)).Value,
                DiscreteAngle.Create(0, DiscreteAngle.DefaultDirectionsNumber).Value);
        FleetComposition firstComposition = firstBuilder.Build().Value;

        FleetCompositionBuilder secondBuilder = new();
        _ = secondBuilder
            .ForFleet(f2, p2)
            .WithinBounds(bounds)
            .AddShip(
                s2,
                _cruiserClass,
                Vector2D.Create(bounds.MinX + (bounds.Width * 0.84), bounds.MinY + (bounds.Height * 0.58)).Value,
                DiscreteAngle.Create(4, DiscreteAngle.DefaultDirectionsNumber).Value)
            .AddShip(
                s2Escort,
                _interceptorClass,
                Vector2D.Create(bounds.MinX + (bounds.Width * 0.82), bounds.MinY + (bounds.Height * 0.32)).Value,
                DiscreteAngle.Create(4, DiscreteAngle.DefaultDirectionsNumber).Value);
        FleetComposition secondComposition = secondBuilder.Build().Value;

        Func<IBotCommandSource> f1Factory = firstBotFactory ?? (static () => new HunterBot(PlasmaTorpedoId));
        Func<IBotCommandSource> f2Factory = secondBotFactory ?? (static () => new KiterBot(PulseLaserId));

        BattleSessionBlueprint blueprint = new(
            sessionId,
            firstComposition,
            secondComposition,
            f1Factory,
            f2Factory,
            withRulePlugins);

        return AssembleFromBlueprint(blueprint, seed, maxTicks, isRated);
    }

    public AssembledBattleSetup CreateSingleShipDuelSetup(
        SessionId sessionId,
        int seed,
        int maxTicks,
        bool withRulePlugins,
        Func<IBotCommandSource> firstBotFactory,
        Func<IBotCommandSource> secondBotFactory,
        PlayerId? firstPlayerId = null,
        PlayerId? secondPlayerId = null,
        SectorBounds? arenaBounds = null)
    {
        ArgumentNullException.ThrowIfNull(firstBotFactory);
        ArgumentNullException.ThrowIfNull(secondBotFactory);

        SectorBounds bounds = arenaBounds ?? StandardArenaBounds;
        PlayerId p1 = firstPlayerId ?? CreateNamedPlayerId("commander-1");
        PlayerId p2 = secondPlayerId ?? CreateNamedPlayerId("ai-rival");
        FleetId f1 = FleetId.From(CreateDeterministicGuid(seed, 101));
        FleetId f2 = FleetId.From(CreateDeterministicGuid(seed, 102));
        ShipId s1 = ShipId.From(CreateDeterministicGuid(seed, 111));
        ShipId s2 = ShipId.From(CreateDeterministicGuid(seed, 112));

        FleetCompositionBuilder firstBuilder = new();
        _ = firstBuilder
            .ForFleet(f1, p1)
            .WithinBounds(bounds)
            .AddShip(
                s1,
                _cruiserClass,
                Vector2D.Create(bounds.MinX + (bounds.Width * 0.18), bounds.MinY + (bounds.Height * 0.50)).Value,
                DiscreteAngle.Create(0, DiscreteAngle.DefaultDirectionsNumber).Value);
        FleetComposition firstComposition = firstBuilder.Build().Value;

        FleetCompositionBuilder secondBuilder = new();
        _ = secondBuilder
            .ForFleet(f2, p2)
            .WithinBounds(bounds)
            .AddShip(
                s2,
                _cruiserClass,
                Vector2D.Create(bounds.MinX + (bounds.Width * 0.82), bounds.MinY + (bounds.Height * 0.50)).Value,
                DiscreteAngle.Create(4, DiscreteAngle.DefaultDirectionsNumber).Value);
        FleetComposition secondComposition = secondBuilder.Build().Value;

        BattleSessionBlueprint blueprint = new(
            sessionId,
            firstComposition,
            secondComposition,
            firstBotFactory,
            secondBotFactory,
            withRulePlugins);

        return AssembleFromBlueprint(blueprint, seed, maxTicks, isRated: false);
    }

    public AssembledBattleSetup CreateRealTimeArenaSetup(
        SessionId sessionId,
        int seed,
        int maxTicks,
        bool withRulePlugins,
        bool humanControlled,
        RealTimePilotCommandSource? humanPilot = null,
        SectorBounds? arenaBounds = null,
        bool isRated = false,
        RealTimeArenaOptions? options = null)
    {
        RealTimeArenaOptions resolved = options ?? new RealTimeArenaOptions(RotateCostsFuel: false);
        SectorBounds bounds = arenaBounds ?? RealTimeArenaBounds;
        PlayerId p1 = CreateNamedPlayerId(humanControlled ? "ТЫ" : "Альфа-ИИ");
        PlayerId p2 = CreateNamedPlayerId(humanControlled ? "Ас-ИИ" : "Омега-ИИ");
        FleetId f1 = FleetId.From(CreateDeterministicGuid(seed, 201));
        FleetId f2 = FleetId.From(CreateDeterministicGuid(seed, 202));

        ShipClassId selectedClassId = RealTimeClassMap.GetValueOrDefault(resolved.PlayerShipClass, StarfighterClassId);
        ShipClass playerClass = ShipClassCatalog.TryGet(selectedClassId, out ShipClass? foundClass)
            ? foundClass
            : _starfighterClass;
        ShipClass wingmanClass = ShipClassCatalog.TryGet(RtInterceptorClassId, out ShipClass? wingClass)
            ? wingClass
            : _starfighterClass;
        ShipClass enemyHeavyClass = ShipClassCatalog.TryGet(RtCruiserClassId, out ShipClass? heavyClass)
            ? heavyClass
            : _starfighterClass;

        bool spawnTwoShips = !humanControlled || resolved.TwoVsTwo;

        FleetCompositionBuilder firstBuilder = new();
        _ = firstBuilder.ForFleet(f1, p1).WithinBounds(bounds);
        ShipId s1 = ShipId.From(CreateDeterministicGuid(seed, 211));
        _ = firstBuilder.AddShip(
            s1,
            playerClass,
            Vector2D.Create(bounds.MinX + (bounds.Width * 0.18), bounds.MinY + (bounds.Height * 0.50)).Value,
            DiscreteAngle.Create(0, RealTimeDirectionsNumber).Value);

        if (spawnTwoShips)
        {
            _ = firstBuilder.AddShip(
                ShipId.From(CreateDeterministicGuid(seed, 213)),
                wingmanClass,
                Vector2D.Create(bounds.MinX + (bounds.Width * 0.22), bounds.MinY + (bounds.Height * 0.72)).Value,
                DiscreteAngle.Create(0, RealTimeDirectionsNumber).Value);
        }

        FleetComposition firstComposition = firstBuilder.Build().Value;

        FleetCompositionBuilder secondBuilder = new();
        _ = secondBuilder.ForFleet(f2, p2).WithinBounds(bounds);
        ShipId s2 = ShipId.From(CreateDeterministicGuid(seed, 212));
        _ = secondBuilder.AddShip(
            s2,
            _starfighterClass,
            Vector2D.Create(bounds.MinX + (bounds.Width * 0.82), bounds.MinY + (bounds.Height * 0.50)).Value,
            DiscreteAngle.Create(RealTimeDirectionsNumber / 2, RealTimeDirectionsNumber).Value);

        if (spawnTwoShips)
        {
            _ = secondBuilder.AddShip(
                ShipId.From(CreateDeterministicGuid(seed, 214)),
                enemyHeavyClass,
                Vector2D.Create(bounds.MinX + (bounds.Width * 0.78), bounds.MinY + (bounds.Height * 0.28)).Value,
                DiscreteAngle.Create(RealTimeDirectionsNumber / 2, RealTimeDirectionsNumber).Value);
        }

        FleetComposition secondComposition = secondBuilder.Build().Value;

        Func<IBotCommandSource> firstBotFactory = humanControlled
            ? (humanPilot is not null
                ? () => humanPilot
                : (static () => new IdleBotCommandSource()))
            : (static () => new ArenaAceBot(RapidPlasmaId, weaponCooldownTicks: 4));
        Func<IBotCommandSource> secondBotFactory = EnemyAiFactoryMap.GetValueOrDefault(
            resolved.EnemyAiType,
            static () => new ArenaAceBot(RapidPlasmaId, weaponCooldownTicks: 4));

        // Real-time 20 Hz tuned rules: supports Flow 4.2 (rotate cost), Flow 4.7 (individual plugin toggles), Flow 3.9, Flow 3.12.
        FuelConsumptionConfig rtFuel = FuelConsumptionConfig.Create(
            moveCost: 1,
            rotateCostPerStep: resolved.RotateCostsFuel ? 1 : 0).Value;
        MeteoriteSpawnConfig rtMeteor = MeteoriteSpawnConfig.Create(
            spawnIntervalTicks: 26,
            maxActiveMeteorites: 8,
            minSpeed: 0.42,
            maxSpeed: 1.02,
            minRadius: 2.6,
            maxRadius: 5.0,
            minImpactForce: 24.0,
            maxImpactForce: 105.0).Value;
        RefuelerConfig rtRefueler = RefuelerConfig.Create(
            fuelCapacity: 400,
            dockingRadius: 14.5,
            speed: 2.2,
            transferPortion: 50,
            lowFuelThresholdRatio: 0.55,
            maxApproachTicks: 44,
            cooldownTicks: 12).Value;

        RulePluginSelection selection = resolved.PluginSelection ?? (withRulePlugins ? RulePluginSelection.All : RulePluginSelection.None);
        SensorProfile? sensorProfile = resolved.FogOfWar
            ? SensorProfile.Create(visionRadius: RealTimeFogVisionRadius, refreshIntervalTicks: 2).Value
            : null;
        DamageModelConfig? damageConfig = resolved.ArmorPiercing
            ? DamageModelConfig.Create(shieldMultiplier: 1.0, hullMultiplier: 1.0, shieldPenetrationRatio: 0.35).Value
            : null;

        BattleSessionBlueprint blueprint = new(
            sessionId,
            firstComposition,
            secondComposition,
            firstBotFactory,
            secondBotFactory,
            withRulePlugins && selection.AnyEnabled,
            rtFuel,
            rtMeteor,
            rtRefueler,
            LogCaptureIntervalTicks: 6,
            TrimRuleBusLog: true,
            PluginSelection: selection,
            SensorProfile: sensorProfile,
            DamageModelConfig: damageConfig);

        return AssembleFromBlueprint(blueprint, seed, maxTicks, isRated);
    }

    public AssembledBattleSetup AssembleSessionFromBlueprint(
        BattleSessionBlueprint blueprint,
        int seed,
        int maxTicks,
        bool isRated)
    {
        ArgumentNullException.ThrowIfNull(blueprint);
        return AssembleFromBlueprint(blueprint, seed, maxTicks, isRated);
    }

    public RoutedSessionHandle BindRestoredRoutedSession(
        BattleSessionExecutionProxy proxy,
        AssembledBattleSetup setup,
        BattleExecutionServer? server = null)
    {
        ArgumentNullException.ThrowIfNull(proxy);
        ArgumentNullException.ThrowIfNull(setup);

        ActiveBattleChecker.MarkBattleStarted(setup.FirstPlayerId);
        ActiveBattleChecker.MarkBattleStarted(setup.SecondPlayerId);
        SessionRouter.RegisterRoute(setup.Session.Id, new ProxyMessageQueueWriterAdapter(proxy));
        return new RoutedSessionHandle(
            proxy,
            SessionRouter,
            ActiveBattleChecker,
            setup.Session.Id,
            setup.FirstPlayerId,
            setup.SecondPlayerId,
            server);
    }

    public async Task<RoutedSessionHandle> RegisterRoutedGameAsync(
        BattleExecutionServer server,
        AssembledBattleSetup setup,
        string? preferredWorkerId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(server);
        ArgumentNullException.ThrowIfNull(setup);

        ActiveBattleChecker.MarkBattleStarted(setup.FirstPlayerId);
        ActiveBattleChecker.MarkBattleStarted(setup.SecondPlayerId);

        try
        {
            GameActor actor = new(setup.Session, setup.FleetCommandSources, TimeProvider.GetUtcNow());
            BattleSessionExecutionProxy proxy = await server
                .RegisterGameAsync(actor, preferredWorkerId, cancellationToken)
                .ConfigureAwait(false);
            SessionRouter.RegisterRoute(setup.Session.Id, new ProxyMessageQueueWriterAdapter(proxy));
            return new RoutedSessionHandle(
                proxy,
                SessionRouter,
                ActiveBattleChecker,
                setup.Session.Id,
                setup.FirstPlayerId,
                setup.SecondPlayerId,
                server);
        }
        catch
        {
            ActiveBattleChecker.MarkBattleEnded(setup.FirstPlayerId);
            ActiveBattleChecker.MarkBattleEnded(setup.SecondPlayerId);
            throw;
        }
    }

    public BattleRuleTelemetryBundle BuildStandardRuleBundle(
        IReadOnlyList<FleetComposition> compositions,
        SectorBounds bounds,
        FuelConsumptionConfig? fuelConfig = null,
        MeteoriteSpawnConfig? meteoriteConfig = null,
        RefuelerConfig? refuelerConfig = null,
        int logCaptureIntervalTicks = 1,
        bool trimRuleBusLog = false,
        RulePluginSelection? pluginSelection = null)
    {
        ArgumentNullException.ThrowIfNull(compositions);

        RulePluginSelection selection = pluginSelection ?? RulePluginSelection.All;
        FuelConsumptionConfig resolvedFuel = fuelConfig
            ?? (Container.Resolve<FuelConsumptionConfig>(DefaultFuelConfigIoCKey).IsSuccess
                ? Container.Resolve<FuelConsumptionConfig>(DefaultFuelConfigIoCKey).Value
                : FuelConsumptionConfig.Standard);
        MeteoriteSpawnConfig resolvedMeteor = meteoriteConfig
            ?? (Container.Resolve<MeteoriteSpawnConfig>(DefaultMeteoriteConfigIoCKey).IsSuccess
                ? Container.Resolve<MeteoriteSpawnConfig>(DefaultMeteoriteConfigIoCKey).Value
                : MeteoriteSpawnConfig.Standard);
        RefuelerConfig resolvedRefueler = refuelerConfig
            ?? (Container.Resolve<RefuelerConfig>(DefaultRefuelerConfigIoCKey).IsSuccess
                ? Container.Resolve<RefuelerConfig>(DefaultRefuelerConfigIoCKey).Value
                : RefuelerConfig.Standard);

        ShipFuelRegistry fuelRegistry = ShipFuelRegistry.CreateForCompositions(compositions, TimeProvider).Value;
        ShipAmmoRegistry ammoRegistry = ShipAmmoRegistry.CreateForCompositions(compositions, TimeProvider).Value;

        FuelRulePlugin fuelPlugin = FuelRulePlugin.Create(fuelRegistry, resolvedFuel).Value;
        AmmoRulePlugin ammoPlugin = AmmoRulePlugin.Create(ammoRegistry).Value;

        MeteoriteCluster cluster = new(TimeProvider);
        BoundaryMeteoriteSpawner spawner = BoundaryMeteoriteSpawner.Create(resolvedMeteor).Value;
        ThresholdMeteoriteImpactPolicy impactPolicy = ThresholdMeteoriteImpactPolicy.CreateDefault();
        MeteoriteRulePlugin meteoritePlugin = MeteoriteRulePlugin.Create(cluster, spawner, impactPolicy).Value;

        RefuelerAutopilot autopilot = new(
            fuelRegistry,
            new LowestFuelTargetSelector(),
            ammoRegistry,
            ammoResupplyPerTransfer: 3);
        if (selection.EnableRefueler)
        {
            for (int index = 0; index < compositions.Count; index++)
            {
                FleetComposition comp = compositions[index];
                double spawnX = index == 0 ? bounds.MinX + 8.0 : bounds.MaxX - 8.0;
                double spawnY = bounds.MinY + (bounds.Height * 0.5);
                RefuelerId refuelerId = RefuelerId.From(CreateDeterministicGuid(index + 1, 900 + index));
                RefuelerUnit unit = RefuelerUnit.CreateFull(
                    refuelerId,
                    comp.FleetId,
                    Vector2D.Create(spawnX, spawnY).Value,
                    resolvedRefueler,
                    TimeProvider).Value;
                _ = autopilot.RegisterUnit(unit);
            }
        }

        RefuelerRulePlugin refuelerPlugin = RefuelerRulePlugin.Create(autopilot).Value;
        RuleTelemetryObserverPlugin observerPlugin = new(
            fuelRegistry,
            ammoRegistry,
            meteoritePlugin,
            refuelerPlugin,
            logCaptureIntervalTicks,
            trimRuleBusLog);

        RuleBusBuilder busBuilder = new(TimeProvider);
        if (selection.EnableFuel)
        {
            _ = busBuilder.AddPlugin(fuelPlugin);
        }

        if (selection.EnableAmmo)
        {
            _ = busBuilder.AddPlugin(ammoPlugin);
        }

        if (selection.EnableMeteorites)
        {
            _ = busBuilder.AddPlugin(meteoritePlugin);
        }

        if (selection.EnableRefueler)
        {
            _ = busBuilder.AddPlugin(refuelerPlugin);
        }

        _ = busBuilder.AddPlugin(observerPlugin);

        RuleBus ruleBus = busBuilder.Build().Value;
        observerPlugin.AttachRuleBusAndCaptureInitial(ruleBus);

        return new BattleRuleTelemetryBundle(ruleBus, observerPlugin, resolvedRefueler.DockingRadius);
    }

    /// <summary>
    /// Atomically hot-reloads shared Context 4 default rule configurations for newly created default-config sessions
    /// using a Copy-on-Write <see cref="ReadOnlyRuleScope"/> swap on <see cref="HotSwapProxyRuleScope"/> (PRAC04).
    /// Writers are serialized by <c>_hotSwapLock</c>; readers remain lock-free via <see cref="Volatile.Read{T}(ref readonly T)"/>.
    /// Already-running sessions keep the rule config instances resolved at assembly time.
    /// </summary>
    public int HotSwapDefaultRuleConfigs(
        FuelConsumptionConfig? fuelConfig = null,
        MeteoriteSpawnConfig? meteoriteConfig = null,
        RefuelerConfig? refuelerConfig = null)
    {
        using (_hotSwapLock.EnterScope())
        {
            int nextVersion = Interlocked.Increment(ref _hotReloadVersion);
            IRuleScope previousLayer = _hotSwapScope.Parent;

            FuelConsumptionConfig effectiveFuel = fuelConfig
                ?? (ResolveFromScopeOrDefault(previousLayer, DefaultFuelConfigIoCKey, FuelConsumptionConfig.Standard));
            MeteoriteSpawnConfig effectiveMeteor = meteoriteConfig
                ?? (ResolveFromScopeOrDefault(previousLayer, DefaultMeteoriteConfigIoCKey, MeteoriteSpawnConfig.Standard));
            RefuelerConfig effectiveRefueler = refuelerConfig
                ?? (ResolveFromScopeOrDefault(previousLayer, DefaultRefuelerConfigIoCKey, RefuelerConfig.Standard));

            DictionaryRuleScope nextLayer = new($"BaseGameRulesScope-v{nextVersion}", _rootScope);
            nextLayer.Register(DefaultFuelConfigIoCKey, _ => effectiveFuel);
            nextLayer.Register(DefaultMeteoriteConfigIoCKey, _ => effectiveMeteor);
            nextLayer.Register(DefaultRefuelerConfigIoCKey, _ => effectiveRefueler);

            _hotSwapScope.SwapTarget(nextLayer.ToReadOnly());
            return nextVersion;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _tournamentSubscription?.Dispose();
        Container.Dispose();
    }

    private AssembledBattleSetup AssembleFromBlueprint(
        BattleSessionBlueprint blueprint,
        int seed,
        int maxTicks,
        bool isRated)
    {
        BlueprintRegistry.Register(blueprint);

        DictionaryRuleScope sessionScope = CreateSessionScope(blueprint.SessionId);
        IRuleScope previousScope = Container.SetCurrentScope(sessionScope);

        QueuedBotCommandSource firstQueuedSource = new(blueprint.FirstBotFactory());
        QueuedBotCommandSource secondQueuedSource = new(blueprint.SecondBotFactory());

        BattleRuleTelemetryBundle? ruleBundle = null;
        IRuleExecutionPipeline pipeline = new NoOpRuleExecutionPipeline();
        RulePluginSelection selection = blueprint.PluginSelection
            ?? (blueprint.WithRulePlugins ? RulePluginSelection.All : RulePluginSelection.None);
        try
        {
            if (blueprint.WithRulePlugins && selection.AnyEnabled)
            {
                FleetComposition[] compositions = [blueprint.FirstComposition, blueprint.SecondComposition];
                ruleBundle = Container.Resolve<BattleRuleTelemetryBundle>(
                    RuleBundleFactoryIoCKey,
                    compositions,
                    blueprint.FirstComposition.SectorBounds,
                    blueprint.CustomFuelConfig,
                    blueprint.CustomMeteoriteConfig,
                    blueprint.CustomRefuelerConfig,
                    blueprint.LogCaptureIntervalTicks,
                    blueprint.TrimRuleBusLog,
                    selection).Value;
                pipeline = ruleBundle.RuleBus;
            }
        }
        finally
        {
            _ = Container.SetCurrentScope(previousScope);
        }

        BattleSessionConfig config = BattleSessionConfig.Create(
            blueprint.SessionId,
            SeasonId,
            blueprint.FirstComposition.SectorBounds,
            maxTicks,
            seed,
            isRated).Value;

        BattleSessionPolicies policies = new()
        {
            RulePipeline = pipeline,
            SensorPolicy = blueprint.SensorProfile is { } profile
                ? PeriodicSensorPolicy.Create(profile, TimeProvider).Value
                : null,
            DamageModel = blueprint.DamageModelConfig is { } dmgCfg
                ? ShieldFirstDamageModel.Create(dmgCfg, TimeProvider).Value
                : null,
        };

        BattleSession session = BattleSession.Create(
            config,
            new BattleFleetParticipant(blueprint.FirstComposition, firstQueuedSource),
            new BattleFleetParticipant(blueprint.SecondComposition, secondQueuedSource),
            WeaponCatalog,
            TimeProvider,
            policies);

        Dictionary<FleetId, QueuedBotCommandSource> sources = new()
        {
            [blueprint.FirstComposition.FleetId] = firstQueuedSource,
            [blueprint.SecondComposition.FleetId] = secondQueuedSource,
        };

        return new AssembledBattleSetup(
            session,
            sources,
            ruleBundle,
            blueprint.FirstComposition.Placements[0].ShipId,
            blueprint.SecondComposition.Placements[0].ShipId,
            blueprint.FirstComposition.FleetId,
            blueprint.SecondComposition.FleetId,
            blueprint.FirstComposition.PlayerId,
            blueprint.SecondComposition.PlayerId,
            blueprint,
            sessionScope);
    }

    private static TValue ResolveFromScopeOrDefault<TValue>(IRuleScope scope, string key, TValue fallback)
    {
        if (scope.TryGetFactory(key, out Func<object?[], object>? factory) && factory([]) is TValue typed)
        {
            return typed;
        }

        return fallback;
    }

    private BattleRuleTelemetryBundle BuildRuleBundleFromIoC(object?[] args)
    {
        if (args.Length >= 2
            && args[0] is IReadOnlyList<FleetComposition> compositions
            && args[1] is SectorBounds bounds)
        {
            FuelConsumptionConfig? fuelCfg = args.Length >= 3 ? args[2] as FuelConsumptionConfig? : null;
            MeteoriteSpawnConfig? meteorCfg = args.Length >= 4 ? args[3] as MeteoriteSpawnConfig? : null;
            RefuelerConfig? refuelCfg = args.Length >= 5 ? args[4] as RefuelerConfig? : null;
            int logInterval = args.Length >= 6 && args[5] is int parsedInterval ? parsedInterval : 1;
            bool trimLog = args.Length >= 7 && args[6] is bool parsedTrim && parsedTrim;
            RulePluginSelection? selection = args.Length >= 8 && args[7] is RulePluginSelection parsedSel
                ? parsedSel
                : null;
            return BuildStandardRuleBundle(compositions, bounds, fuelCfg, meteorCfg, refuelCfg, logInterval, trimLog, selection);
        }

        throw new InvalidOperationException("Invalid arguments for Rules.StandardBundleFactory.");
    }

    private Func<GameExecutionSnapshot, RestoredBattleSessionRegistration> CreateSnapshotRestorerStrategy()
    {
        return snapshot =>
        {
            ISessionBlueprintRegistry registry = Container.Resolve<ISessionBlueprintRegistry>(BlueprintRegistryIoCKey).Value;
            if (registry.TryGet(snapshot.SessionId, out BattleSessionBlueprint? blueprint))
            {
                AssembledBattleSetup exactRebuild = AssembleFromBlueprint(
                    blueprint,
                    snapshot.Config.Seed,
                    snapshot.Config.MaxTicks,
                    snapshot.Config.IsRated);
                return new RestoredBattleSessionRegistration(exactRebuild.Session, exactRebuild.FleetCommandSources);
            }

            // Fallback reconstruction is restricted strictly to standard 2-fleet x 2-ship duels
            // (and verified bit-for-bit against RadarSnapshot by RestoreFromSnapshotAsync).
            if (snapshot.RadarSnapshot.Fleets.Count != 2
                || snapshot.RadarSnapshot.Fleets[0].Ships.Count != 2
                || snapshot.RadarSnapshot.Fleets[1].Ships.Count != 2)
            {
                throw new InvalidOperationException(
                    $"No blueprint is registered for non-standard session '{snapshot.SessionId}'. Register a BattleSessionBlueprint before restoring.");
            }

            FleetTelemetrySnapshot firstFleet = snapshot.RadarSnapshot.Fleets[0];
            FleetTelemetrySnapshot secondFleet = snapshot.RadarSnapshot.Fleets[1];

            AssembledBattleSetup rebuilt = CreateStandardDuelSetup(
                snapshot.SessionId,
                snapshot.Config.Seed,
                snapshot.Config.MaxTicks,
                withRulePlugins: true,
                firstPlayerId: firstFleet.PlayerId,
                secondPlayerId: secondFleet.PlayerId,
                isRated: snapshot.Config.IsRated,
                arenaBounds: snapshot.Config.SectorBounds,
                firstFleetId: firstFleet.FleetId,
                secondFleetId: secondFleet.FleetId,
                firstFlagshipId: firstFleet.Ships[0].Id,
                secondFlagshipId: secondFleet.Ships[0].Id);

            return new RestoredBattleSessionRegistration(rebuilt.Session, rebuilt.FleetCommandSources);
        };
    }

    private static Guid CreateDeterministicGuid(int seed, int salt)
    {
        byte[] bytes = new byte[16];
        BitConverter.TryWriteBytes(bytes.AsSpan(0, 4), seed);
        BitConverter.TryWriteBytes(bytes.AsSpan(4, 4), salt);
        bytes[8] = 0x5B;
        bytes[9] = 0xA7;
        return new Guid(bytes);
    }
}
