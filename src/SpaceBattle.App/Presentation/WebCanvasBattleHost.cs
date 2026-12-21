using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

using SpaceBattle.App.Bots;
using SpaceBattle.App.Composition;
using SpaceBattle.App.Demo;
using SpaceBattle.App.Endpoint;
using SpaceBattle.BattleCore.Abstractions;
using SpaceBattle.BattleCore.Catalogs;
using SpaceBattle.BattleCore.Commands;
using SpaceBattle.BattleCore.Entities;
using SpaceBattle.BattleCore.Execution;
using SpaceBattle.BattleCore.Policies;
using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.BattleCore.Session;
using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;
using SpaceBattle.Rules.Bus;
using SpaceBattle.Rules.Meteorites;
using SpaceBattle.Rules.Refueling;
using SpaceBattle.Tournament.Leaderboard;
using SpaceBattle.Tournament.Profiles;
using SpaceBattle.Tournament.RatingSystem;
using SpaceBattle.Tournament.Services;

namespace SpaceBattle.App.Presentation;

/// <summary>
/// Local zero-dependency HTTP + SSE server hosting a silky-smooth <c>60 FPS</c> real-time HTML5 Canvas arena
/// backed directly by <see cref="BattleExecutionServer"/>, <see cref="BattleSessionExecutionProxy"/>,
/// <see cref="BattleCore.Commands.MacroBattleCommand"/>, and Thread-Confined <see cref="RuleTelemetrySnapshot"/>.
/// </summary>
public sealed class WebCanvasBattleHost : IDisposable
{
    private const int ServerTickIntervalMs = 50;
    private const int SseHeartbeatSeconds = 15;
    private const int MaxTicksPerMatch = 1800;
    private const int MaxWorkerPoolSize = 8;

    private static readonly JsonSerializerOptions WebJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
    };

    private static readonly JsonSerializerOptions PrettyJsonOptions = new()
    {
        WriteIndented = true,
    };

    private static readonly FrozenDictionary<(bool HasAction, bool HasTick), string> PluginHookLabels =
        new Dictionary<(bool HasAction, bool HasTick), string>
        {
            [(true, true)] = "action+tick",
            [(true, false)] = "action",
            [(false, true)] = "tick",
            [(false, false)] = "passive",
        }.ToFrozenDictionary();

    private static readonly FrozenDictionary<string, WeaponTypeId> WebWeaponMap =
        new Dictionary<string, WeaponTypeId>(StringComparer.OrdinalIgnoreCase)
        {
            ["rapid-plasma"] = SpaceBattleCompositionRoot.RapidPlasmaId,
            ["plasma"] = SpaceBattleCompositionRoot.RapidPlasmaId,
            ["rt-laser"] = SpaceBattleCompositionRoot.RtLaserId,
            ["laser"] = SpaceBattleCompositionRoot.RtLaserId,
            ["rt-torpedo"] = SpaceBattleCompositionRoot.RtTorpedoId,
            ["torpedo"] = SpaceBattleCompositionRoot.RtTorpedoId,
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenDictionary<string, string> ShipClassAliases =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["starfighter"] = "starfighter",
            ["interceptor"] = "interceptor",
            ["rt-interceptor"] = "interceptor",
            ["cruiser"] = "cruiser",
            ["rt-cruiser"] = "cruiser",
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenDictionary<string, string> EnemyAiAliases =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["ace"] = "ace",
            ["hunter"] = "hunter",
            ["kiter"] = "kiter",
            ["sniper"] = "sniper",
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    private readonly SpaceBattleCompositionRoot _root;
    private readonly HttpListener _listener = new();
    private readonly SemaphoreSlim _sessionGate = new(1, 1);
    private readonly SemaphoreSlim _tournamentGate = new(1, 1);
    private readonly ConcurrentDictionary<long, Channel<string>> _sseChannels = new();
    private readonly ConcurrentDictionary<long, Channel<string>> _wsChannels = new();
    private readonly Dictionary<string, Action<RealTimePilotCommandSource>> _oneShotHandlers;
    private readonly Dictionary<string, Func<HttpListenerContext, CancellationToken, Task>> _routes;
    private readonly Dictionary<string, Func<JsonElement, Channel<string>, CancellationToken, Task>> _wsMessageHandlers;
    private readonly CancellationTokenSource _lifetimeCts = new();
    private readonly CountdownEvent _activeRequests = new(1);
    private readonly List<string> _tournamentLogs = [];

    private BattleExecutionServer? _server;
    private BattleEndpointGateway? _endpointGateway;
    private RoutedSessionHandle? _routedHandle;
    private BattleSessionExecutionProxy? _proxy;
    private AssembledBattleSetup? _setup;
    private RealTimePilotCommandSource? _humanPilot;
    private ArenaAceBot? _wingmanBot;
    private SectorRadarSnapshot? _latestRadar;
    private IReadOnlyList<IDomainEvent> _latestTickEvents = [];
    private BattleSessionCompletedEvent? _lastCompletedArenaEvent;
    private BattleSessionCompletedEvent? _lastTournamentEvent;
    private SeasonFinalStandings? _closedSeasonStandings;
    private string _activeWorkerId = "worker-1";
    private string _playerShipClass = "starfighter";
    private string _enemyAiType = "ace";
    private bool _humanControlled = true;
    private bool _withRulePlugins = true;
    private bool _twoVsTwo;
    private bool _fogOfWar;
    private bool _armorPiercing;
    private bool _rotateCostsFuel;
    private RulePluginSelection _pluginSelection = RulePluginSelection.All;
    private WeaponTypeId _activeWeaponId = SpaceBattleCompositionRoot.RapidPlasmaId;
    private bool _realTimeRunning = true;
    private bool _waitingFirstInput = true;
    private bool _arenaMatchPublished;
    private int _seed = 2026;
    private int _serverInstance = 1;
    private int _nextWorkerNumber = 2;
    private int _tournamentSeasonNumber = 1;
    private int _tournamentDuplicatesSkipped;
    private long _nextClientId;
    private long _lastStepTimestamp;
    private string _lastBanner = "Зажми W/Ц для полёта, A/Ф и D/В – плавный вираж, Space/А – торпеды, V/М – полный экран!";
    private Task? _serverLoopTask;
    private Task? _simulationLoopTask;
    private int _stopped;
    private int _disposed;

    public WebCanvasBattleHost(SpaceBattleCompositionRoot root, int port = 0)
    {
        ArgumentNullException.ThrowIfNull(root);
        _root = root;
        RegisterDefaultCallsigns(_root);

        Port = port > 0 ? port : FindAvailableLoopbackPort();
        BaseUri = new Uri(string.Create(CultureInfo.InvariantCulture, $"http://127.0.0.1:{Port}/"));
        _listener.Prefixes.Add(BaseUri.AbsoluteUri);

        _oneShotHandlers = new Dictionary<string, Action<RealTimePilotCommandSource>>(StringComparer.OrdinalIgnoreCase)
        {
            ["move"] = static pilot => pilot.TriggerOneShotMove(),
            ["left"] = static pilot => pilot.TriggerOneShotTurn(+1),
            ["right"] = static pilot => pilot.TriggerOneShotTurn(-1),
            ["fire"] = static pilot => pilot.TriggerOneShotFire(),
            ["hold"] = static _ => { },
        };

        _routes = new Dictionary<string, Func<HttpListenerContext, CancellationToken, Task>>(StringComparer.OrdinalIgnoreCase)
        {
            ["/"] = HandleIndexHtmlAsync,
            ["/api/state"] = HandleGetStateAsync,
            ["/api/stream"] = HandleSseStreamAsync,
            ["/ws"] = HandleWebSocketAsync,
            ["/api/input"] = HandleInputStateAsync,
            ["/api/command"] = HandleOneShotCommandAsync,
            ["/api/weapon"] = HandleSelectWeaponAsync,
            ["/api/migrate"] = HandleMigrateAsync,
            ["/api/control"] = HandleControlAsync,
            ["/api/restart"] = HandleRestartAsync,
            ["/api/workers/scale"] = HandleWorkerScaleAsync,
            ["/api/snapshot/live"] = HandleLiveSnapshotRestoreAsync,
            ["/api/snapshot/demo"] = HandleReferenceSnapshotDemoAsync,
            ["/api/snapshot/two-process"] = HandleTwoProcessMigrationAsync,
            ["/api/benchmark"] = HandleEndpointBenchmarkAsync,
            ["/api/ioc/patterns"] = HandleCoursePatternsAsync,
            ["/api/ocp/compare"] = HandleOcpCompareAsync,
            ["/api/tournament/state"] = HandleTournamentStateAsync,
            ["/api/tournament/mini"] = HandleTournamentMiniAsync,
            ["/api/tournament/publish-arena"] = HandleTournamentPublishArenaAsync,
            ["/api/tournament/duplicate"] = HandleTournamentDuplicateAsync,
            ["/api/tournament/anti-win-trading"] = HandleTournamentAntiWinTradingAsync,
            ["/api/tournament/history"] = HandleTournamentHistoryAsync,
            ["/api/tournament/deactivate"] = HandleTournamentDeactivateAsync,
            ["/api/tournament/close-season"] = HandleTournamentCloseSeasonAsync,
            ["/api/tournament/reset"] = HandleTournamentResetAsync,
        };

        _wsMessageHandlers = new Dictionary<string, Func<JsonElement, Channel<string>, CancellationToken, Task>>(StringComparer.OrdinalIgnoreCase)
        {
            ["ping"] = HandleWsPingAsync,
            ["input"] = HandleWsInputAsync,
            ["command"] = HandleWsCommandAsync,
            ["weapon"] = HandleWsWeaponAsync,
        };
    }

    public int Port { get; }

    public Uri BaseUri { get; }

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        _listener.Start();
        try
        {
            await InitializeBattleAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            if (_listener.IsListening)
            {
                _listener.Stop();
            }

            throw;
        }

        _serverLoopTask = Task.Run(() => AcceptHttpLoopAsync(_lifetimeCts.Token), CancellationToken.None);
        _simulationLoopTask = Task.Run(() => RunSimulationLoopAsync(_lifetimeCts.Token), CancellationToken.None);
    }

    public async Task StopAsync()
    {
        if (Interlocked.Exchange(ref _stopped, 1) != 0)
        {
            return;
        }

        if (!_lifetimeCts.IsCancellationRequested)
        {
            await _lifetimeCts.CancelAsync().ConfigureAwait(false);
        }

        CompleteAllSseChannels();

        if (_listener.IsListening)
        {
            _listener.Stop();
        }

        if (_serverLoopTask is not null)
        {
            await _serverLoopTask.ConfigureAwait(false);
        }

        if (_simulationLoopTask is not null)
        {
            await _simulationLoopTask.ConfigureAwait(false);
        }

        _ = _activeRequests.Signal();
        _ = _activeRequests.Wait(TimeSpan.FromSeconds(2));

        await _sessionGate.WaitAsync().ConfigureAwait(false);
        try
        {
            _routedHandle?.Dispose();
            _routedHandle = null;
            _server?.Dispose();
            _server = null;
            _proxy = null;
            _setup = null;
            Volatile.Write(ref _humanPilot, null);
        }
        finally
        {
            _ = _sessionGate.Release();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        StopAsync().GetAwaiter().GetResult();
        _listener.Close();
        _activeRequests.Dispose();
        _tournamentGate.Dispose();
        _sessionGate.Dispose();
        _lifetimeCts.Dispose();
    }

    private async Task InitializeBattleAsync(CancellationToken cancellationToken)
    {
        string initialJson;
        await _sessionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            initialJson = await InitializeBattleUnderLockAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _ = _sessionGate.Release();
        }

        BroadcastSseJson(initialJson);
    }

    private async Task<string> InitializeBattleUnderLockAsync(CancellationToken cancellationToken)
    {
        _routedHandle?.Dispose();
        _routedHandle = null;
        _server?.Dispose();

        WorkerOptions workerOptions = CreateArenaWorkerOptions();

        _server = new BattleExecutionServer(_root.TimeProvider, workerOptions, initialWorkerCount: 2);
        _endpointGateway = _root.CreateEndpointGateway(_server);
        _activeWorkerId = "worker-1";
        _nextWorkerNumber = 2;
        _realTimeRunning = true;
        Volatile.Write(ref _waitingFirstInput, _humanControlled);
        _lastStepTimestamp = 0;
        _lastCompletedArenaEvent = null;
        _arenaMatchPublished = false;

        WeaponType activeWeapon = _root.WeaponCatalog.TryGet(_activeWeaponId, out WeaponType? foundWeapon)
            ? foundWeapon
            : _root.WeaponCatalog.GetAll()[0];
        RealTimePilotCommandSource pilot = new(activeWeapon.Id, weaponCooldownTicks: activeWeapon.CooldownTicks);
        Volatile.Write(ref _humanPilot, pilot);
        _wingmanBot = _humanControlled && _twoVsTwo
            ? new ArenaAceBot(SpaceBattleCompositionRoot.RtLaserId, weaponCooldownTicks: 3)
            : null;

        RulePluginSelection effectiveSelection = _withRulePlugins ? _pluginSelection : RulePluginSelection.None;
        RealTimeArenaOptions arenaOptions = new(
            PlayerShipClass: _playerShipClass,
            EnemyAiType: _enemyAiType,
            TwoVsTwo: _twoVsTwo,
            FogOfWar: _fogOfWar,
            ArmorPiercing: _armorPiercing,
            RotateCostsFuel: _rotateCostsFuel,
            PluginSelection: effectiveSelection);

        SessionId sessionId = SessionId.New();
        // Human pilot commands flow strictly through BattleEndpointGateway (O(1) routing + Rate Limiter + JSON ExecutedCommands).
        _setup = _root.CreateRealTimeArenaSetup(
            sessionId,
            _seed,
            maxTicks: MaxTicksPerMatch,
            withRulePlugins: _withRulePlugins && effectiveSelection.AnyEnabled,
            humanControlled: _humanControlled,
            humanPilot: null,
            isRated: true,
            options: arenaOptions);

        _routedHandle = await _root
            .RegisterRoutedGameAsync(_server, _setup, preferredWorkerId: _activeWorkerId, cancellationToken)
            .ConfigureAwait(false);
        _proxy = _routedHandle.Proxy;

        _latestRadar = await _proxy.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
        _latestTickEvents = [];

        string modeLabel = _humanControlled
            ? (_twoVsTwo ? "Ты + Ведомый (2×2)" : "Ты vs ИИ")
            : "Демо 2×2 (Боты)";
        string rulesLabel = _withRulePlugins && effectiveSelection.AnyEnabled
            ? "RuleBus: ON"
            : "RuleBus: OFF (чистый BattleCore)";
        string tacticalNote = string.Create(
            CultureInfo.InvariantCulture,
            $"{_playerShipClass} vs {_enemyAiType}{(_fogOfWar ? " | Fog3.12" : string.Empty)}{(_armorPiercing ? " | Piercing3.9" : string.Empty)}");
        _lastBanner = _waitingFirstInput
            ? string.Create(CultureInfo.InvariantCulture, $"Готов ({modeLabel} | {tacticalNote} | {rulesLabel}) – нажми W/A/D/Space (Ц/Ф/В/А), [1/2/3] оружие!")
            : string.Create(CultureInfo.InvariantCulture, $"Бой запущен ({modeLabel} | {tacticalNote} | {rulesLabel} | Seed {_seed})");

        return JsonSerializer.Serialize(BuildStatePayload(_latestRadar, _latestTickEvents), WebJsonOptions);
    }

    private async Task RunSimulationLoopAsync(CancellationToken cancellationToken)
    {
        using PeriodicTimer timer = new(TimeSpan.FromMilliseconds(ServerTickIntervalMs));
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                await StepTickIfRealTimeActiveAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Graceful shutdown.
        }
    }

    private async Task StepTickIfRealTimeActiveAsync(CancellationToken cancellationToken)
    {
        (string? broadcastJson, BattleSessionCompletedEvent? completedEvent) = (null, null);

        await _sessionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_realTimeRunning
                || (_humanControlled && _waitingFirstInput)
                || _proxy is null
                || _latestRadar is null
                || _latestRadar.Status != BattleSessionStatus.Running)
            {
                return;
            }

            if (_lastStepTimestamp != 0
                && _root.TimeProvider.GetElapsedTime(_lastStepTimestamp) < TimeSpan.FromMilliseconds(ServerTickIntervalMs * 0.65))
            {
                return;
            }

            (broadcastJson, completedEvent) = await StepSingleTickUnderLockAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _ = _sessionGate.Release();
        }

        await FinalizeStepBroadcastAndAutoPublishAsync(broadcastJson, completedEvent, cancellationToken).ConfigureAwait(false);
    }

    private async Task<(string? BroadcastJson, BattleSessionCompletedEvent? CompletedEvent)> StepSingleTickUnderLockAsync(
        CancellationToken cancellationToken)
    {
        if (_proxy is null || _latestRadar is null || _latestRadar.Status != BattleSessionStatus.Running)
        {
            return (null, null);
        }

        // Route every live human pilot (and optional 2v2 AI wingman) command through BattleEndpointGateway.
        if (_humanControlled
            && _humanPilot is not null
            && _endpointGateway is not null
            && _setup is not null
            && _latestRadar.Fleets.Count > 0)
        {
            FleetTelemetrySnapshot friendlyFleet = _latestRadar.Fleets[0];
            int nextTick = _latestRadar.TickNumber + 1;
            IReadOnlyList<IBattleCommand> humanCommands = _humanPilot.ConsumeIntentCommandsForTick(
                friendlyFleet.Ships,
                nextTick,
                includeIdleHold: false,
                flagshipOnly: _twoVsTwo);
            for (int idx = 0; idx < humanCommands.Count; idx++)
            {
                _ = _endpointGateway.SubmitUserMessage(
                    "web-pilot",
                    _setup.Session.Id,
                    new SubmitFleetCommandMessage(_setup.FirstFleetId, humanCommands[idx]));
            }

            if (_twoVsTwo && _wingmanBot is not null && friendlyFleet.Ships.Count > 1)
            {
                ShipTelemetry[] wingmen = new ShipTelemetry[friendlyFleet.Ships.Count - 1];
                for (int w = 1; w < friendlyFleet.Ships.Count; w++)
                {
                    wingmen[w - 1] = friendlyFleet.Ships[w];
                }

                BotDecisionContext wingContext = new(
                    _setup.FirstFleetId,
                    nextTick,
                    _latestRadar.SectorBounds,
                    wingmen,
                    friendlyFleet.Visibility.VisibleEnemyShips,
                    friendlyFleet.Visibility.VisibleMissiles);
                IReadOnlyList<IBattleCommand> wingCommands = _wingmanBot.GetCommands(wingContext);
                for (int idx = 0; idx < wingCommands.Count; idx++)
                {
                    _ = _endpointGateway.SubmitUserMessage(
                        "web-wingman",
                        _setup.Session.Id,
                        new SubmitFleetCommandMessage(_setup.FirstFleetId, wingCommands[idx]));
                }
            }
        }

        DomainResult<TickExecutionReport> stepResult = await _proxy
            .StepTickAsync(cancellationToken)
            .ConfigureAwait(false);

        if (stepResult.IsFailure)
        {
            return (null, null);
        }

        _latestRadar = stepResult.Value.RadarSnapshot;
        _latestTickEvents = stepResult.Value.TickEvents;
        _lastStepTimestamp = _root.TimeProvider.GetTimestamp();

        BattleSessionCompletedEvent? completedEvent = null;
        if (stepResult.Value.Status == BattleSessionStatus.Completed)
        {
            completedEvent = stepResult.Value.CompletedEvent;
            _lastCompletedArenaEvent = completedEvent;

            // Immediately release ActiveBattleChecker & route so Flow 5.3 pending deactivation can auto-complete!
            _routedHandle?.Dispose();
            _routedHandle = null;

            string summary = stepResult.Value.Outcome.Status == VictoryEvaluationStatus.Victory
                && stepResult.Value.Outcome.WinnerPlayerId is { } winId
                    ? string.Create(CultureInfo.InvariantCulture, $"Победитель: {_root.ResolvePlayerCallsign(winId)}")
                    : "Ничья";
            _lastBanner = string.Create(
                CultureInfo.InvariantCulture,
                $"Бой завершён на тике {stepResult.Value.TickNumber} – {summary}! Результат автоматически отправлен в Турнир (Контекст 5).");
        }

        string json = JsonSerializer.Serialize(BuildStatePayload(_latestRadar, _latestTickEvents), WebJsonOptions);
        return (json, completedEvent);
    }

    private async Task FinalizeStepBroadcastAndAutoPublishAsync(
        string? broadcastJson,
        BattleSessionCompletedEvent? completedEvent,
        CancellationToken cancellationToken)
    {
        if (broadcastJson is not null)
        {
            BroadcastSseJson(broadcastJson);
        }

        if (completedEvent is null)
        {
            return;
        }

        bool published = false;
        await _tournamentGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_root.Leaderboard.Status == SeasonStatus.Open && completedEvent.SeasonId == _root.SeasonId)
            {
                int reportsBefore = _root.TournamentConsumer.Reports.Count;
                int pendingBefore = _root.TournamentConsumer.CompletedPendingDeactivationsCount;
                await _root.EventBus.PublishAsync(completedEvent, cancellationToken).ConfigureAwait(false);
                _lastTournamentEvent = completedEvent;

                if (_root.TournamentConsumer.Reports.Count > reportsBefore)
                {
                    BattleSessionProcessingReport report = _root.TournamentConsumer.Reports[reportsBefore];
                    string p1 = _root.ResolvePlayerCallsign(completedEvent.FirstPlayerId);
                    string p2 = _root.ResolvePlayerCallsign(completedEvent.SecondPlayerId);
                    int autoCompleted = _root.TournamentConsumer.CompletedPendingDeactivationsCount - pendingBefore;
                    string deactNote = autoCompleted > 0
                        ? $" | Flow 5.3: автозавершено отложенных деактиваций: {autoCompleted}"
                        : string.Empty;
                    AppendTournamentLog(string.Create(
                        CultureInfo.InvariantCulture,
                        $"Автопубликация Арены (3 -> 5): {p1} vs {p2} -> {report.Outcome}{deactNote}."));
                    published = true;
                }
            }
        }
        finally
        {
            _ = _tournamentGate.Release();
        }

        if (published)
        {
            string? updatedJson = null;
            await _sessionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                _arenaMatchPublished = true;
                if (_latestRadar is not null)
                {
                    updatedJson = JsonSerializer.Serialize(BuildStatePayload(_latestRadar, []), WebJsonOptions);
                }
            }
            finally
            {
                _ = _sessionGate.Release();
            }

            if (updatedJson is not null)
            {
                BroadcastSseJson(updatedJson);
            }
        }
    }

    private async Task AcceptHttpLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested && _listener.IsListening)
        {
            HttpListenerContext? context;
            try
            {
                context = await _listener.GetContextAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (HttpListenerException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }

            if (_activeRequests.TryAddCount())
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await DispatchRequestAsync(context, cancellationToken).ConfigureAwait(false);
                    }
                    finally
                    {
                        _ = _activeRequests.Signal();
                    }
                }, CancellationToken.None);
            }
            else
            {
                context.Response.Abort();
            }
        }
    }

    private async Task DispatchRequestAsync(HttpListenerContext context, CancellationToken cancellationToken)
    {
        try
        {
            string path = context.Request.Url?.AbsolutePath ?? "/";
            if (_routes.TryGetValue(path, out Func<HttpListenerContext, CancellationToken, Task>? handler))
            {
                await handler(context, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await WriteTextResponseAsync(context.Response, 404, "text/plain; charset=utf-8", "Not found")
                    .ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            SafeAbortResponse(context.Response);
        }
        catch (HttpListenerException)
        {
            // Client disconnected.
        }
        catch (IOException)
        {
            // Client closed socket.
        }
        catch (ObjectDisposedException)
        {
            // Listener shutting down.
        }
        catch (Exception ex)
        {
            try
            {
                string errorJson = JsonSerializer.Serialize(
                    new { ok = false, message = ex.Message },
                    WebJsonOptions);
                await WriteTextResponseAsync(context.Response, 500, "application/json; charset=utf-8", errorJson)
                    .ConfigureAwait(false);
            }
            catch (Exception)
            {
                SafeAbortResponse(context.Response);
            }
        }
    }

    private static Task HandleIndexHtmlAsync(HttpListenerContext context, CancellationToken cancellationToken)
    {
        _ = cancellationToken;
        return WriteTextResponseAsync(context.Response, 200, "text/html; charset=utf-8", CanvasPageHtml);
    }

    private async Task HandleGetStateAsync(HttpListenerContext context, CancellationToken cancellationToken)
    {
        string json = await CaptureSerializedStateAsync(cancellationToken).ConfigureAwait(false);
        await WriteTextResponseAsync(context.Response, 200, "application/json; charset=utf-8", json)
            .ConfigureAwait(false);
    }

    private async Task HandleSseStreamAsync(HttpListenerContext context, CancellationToken cancellationToken)
    {
        context.Response.StatusCode = 200;
        context.Response.ContentType = "text/event-stream; charset=utf-8";
        context.Response.Headers["Cache-Control"] = "no-cache";
        context.Response.KeepAlive = true;

        long clientId = Interlocked.Increment(ref _nextClientId);
        Channel<string> channel = Channel.CreateBounded<string>(new BoundedChannelOptions(4)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false,
        });
        _sseChannels[clientId] = channel;

        try
        {
            string initialJson = await CaptureSerializedStateAsync(cancellationToken).ConfigureAwait(false);
            await WriteSseFrameAsync(context.Response, $"data: {initialJson}\n\n", cancellationToken).ConfigureAwait(false);

            while (!cancellationToken.IsCancellationRequested)
            {
                using CancellationTokenSource heartbeatCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                heartbeatCts.CancelAfter(TimeSpan.FromSeconds(SseHeartbeatSeconds));

                bool hasItem;
                try
                {
                    hasItem = await channel.Reader.WaitToReadAsync(heartbeatCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    // Periodic keep-alive ping detects closed browser tabs cleanly without leaking tasks.
                    await WriteSseFrameAsync(context.Response, ": ping\n\n", cancellationToken).ConfigureAwait(false);
                    continue;
                }

                if (!hasItem)
                {
                    break;
                }

                while (channel.Reader.TryRead(out string? payload))
                {
                    await WriteSseFrameAsync(context.Response, $"data: {payload}\n\n", cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Shutdown.
        }
        catch (HttpListenerException)
        {
            // Browser tab closed.
        }
        catch (IOException)
        {
            // Browser socket closed.
        }
        finally
        {
            if (_sseChannels.TryRemove(clientId, out Channel<string>? removed))
            {
                _ = removed.Writer.TryComplete();
            }

            SafeCloseResponse(context.Response);
        }
    }

    private async Task HandleWebSocketAsync(HttpListenerContext context, CancellationToken cancellationToken)
    {
        if (!context.Request.IsWebSocketRequest)
        {
            await WriteTextResponseAsync(context.Response, 400, "text/plain; charset=utf-8", "WebSocket upgrade required.")
                .ConfigureAwait(false);
            return;
        }

        HttpListenerWebSocketContext wsContext = await context
            .AcceptWebSocketAsync(subProtocol: null)
            .ConfigureAwait(false);
        using WebSocket socket = wsContext.WebSocket;

        long clientId = Interlocked.Increment(ref _nextClientId);
        Channel<string> outbound = Channel.CreateBounded<string>(new BoundedChannelOptions(8)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false,
        });
        _wsChannels[clientId] = outbound;

        using CancellationTokenSource linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task sendLoop = RunWebSocketSendLoopAsync(socket, outbound, linkedCts.Token);

        try
        {
            string initialJson = await CaptureSerializedStateAsync(linkedCts.Token).ConfigureAwait(false);
            _ = outbound.Writer.TryWrite(initialJson);

            byte[] buffer = new byte[4096];
            while (socket.State == WebSocketState.Open && !linkedCts.IsCancellationRequested)
            {
                WebSocketReceiveResult result = await socket
                    .ReceiveAsync(new ArraySegment<byte>(buffer), linkedCts.Token)
                    .ConfigureAwait(false);

                if (result.MessageType == WebSocketMessageType.Close)
                {
                    if (socket.State == WebSocketState.CloseReceived)
                    {
                        await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None)
                            .ConfigureAwait(false);
                    }

                    break;
                }

                if (result.MessageType != WebSocketMessageType.Text || result.Count == 0)
                {
                    continue;
                }

                string rawText = Encoding.UTF8.GetString(buffer, 0, result.Count);
                await ProcessWebSocketFrameAsync(rawText, outbound, linkedCts.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Graceful server shutdown.
        }
        catch (WebSocketException)
        {
            // Client disconnected abruptly.
        }
        finally
        {
            if (_wsChannels.TryRemove(clientId, out Channel<string>? removed))
            {
                _ = removed.Writer.TryComplete();
            }

            await linkedCts.CancelAsync().ConfigureAwait(false);
            try
            {
                await sendLoop.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Expected on shutdown.
            }
            catch (WebSocketException)
            {
                // Ignore closed socket.
            }
        }
    }

    private static async Task RunWebSocketSendLoopAsync(
        WebSocket socket,
        Channel<string> outbound,
        CancellationToken cancellationToken)
    {
        while (await outbound.Reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
        {
            while (outbound.Reader.TryRead(out string? payload))
            {
                if (socket.State != WebSocketState.Open)
                {
                    return;
                }

                byte[] bytes = Encoding.UTF8.GetBytes(payload);
                await socket
                    .SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, endOfMessage: true, cancellationToken)
                    .ConfigureAwait(false);
            }
        }
    }

    private async Task ProcessWebSocketFrameAsync(
        string rawJson,
        Channel<string> outbound,
        CancellationToken cancellationToken)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(rawJson);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("type", out JsonElement typeProp)
                && typeProp.GetString() is { } msgType
                && _wsMessageHandlers.TryGetValue(msgType, out Func<JsonElement, Channel<string>, CancellationToken, Task>? handler))
            {
                await handler(doc.RootElement, outbound, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (JsonException)
        {
            // Ignore malformed client frames cleanly without terminating the WebSocket.
        }
    }

    private async Task HandleWsPingAsync(JsonElement frame, Channel<string> outbound, CancellationToken cancellationToken)
    {
        _ = frame;
        int tick = 0;
        await _sessionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            tick = _latestRadar?.TickNumber ?? 0;
        }
        finally
        {
            _ = _sessionGate.Release();
        }

        string pong = JsonSerializer.Serialize(new { type = "pong", tick, wsClients = _wsChannels.Count }, WebJsonOptions);
        _ = outbound.Writer.TryWrite(pong);
    }

    private async Task HandleWsInputAsync(JsonElement frame, Channel<string> outbound, CancellationToken cancellationToken)
    {
        bool thrust = frame.TryGetProperty("thrust", out JsonElement t) && t.ValueKind == JsonValueKind.True;
        bool left = frame.TryGetProperty("left", out JsonElement l) && l.ValueKind == JsonValueKind.True;
        bool right = frame.TryGetProperty("right", out JsonElement r) && r.ValueKind == JsonValueKind.True;
        bool fire = frame.TryGetProperty("fire", out JsonElement f) && f.ValueKind == JsonValueKind.True;
        string client = frame.TryGetProperty("client", out JsonElement c) && c.ValueKind == JsonValueKind.String
            ? c.GetString() ?? "ws"
            : "ws";
        long? seq = frame.TryGetProperty("seq", out JsonElement s) && s.TryGetInt64(out long parsedSeq)
            ? parsedSeq
            : null;

        RealTimePilotIntent intent = new(thrust, left, right, fire);
        RealTimePilotCommandSource? fastPilot = Volatile.Read(ref _humanPilot);
        bool accepted = Volatile.Read(ref _humanControlled)
            && fastPilot is not null
            && fastPilot.TryUpdateSequencedIntent(client, seq, intent);

        if (accepted && (thrust || left || right || fire) && Volatile.Read(ref _waitingFirstInput))
        {
            (string? broadcastJson, BattleSessionCompletedEvent? completedEvent) = (null, null);
            await _sessionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_humanControlled && _waitingFirstInput && ReferenceEquals(_humanPilot, fastPilot))
                {
                    Volatile.Write(ref _waitingFirstInput, false);
                    (broadcastJson, completedEvent) = await StepSingleTickUnderLockAsync(cancellationToken).ConfigureAwait(false);
                }
            }
            finally
            {
                _ = _sessionGate.Release();
            }

            await FinalizeStepBroadcastAndAutoPublishAsync(broadcastJson, completedEvent, cancellationToken).ConfigureAwait(false);
        }

        _ = outbound.Writer.TryWrite(JsonSerializer.Serialize(new { type = "ack", accepted }, WebJsonOptions));
    }

    private async Task HandleWsCommandAsync(JsonElement frame, Channel<string> outbound, CancellationToken cancellationToken)
    {
        string action = frame.TryGetProperty("action", out JsonElement a) && a.ValueKind == JsonValueKind.String
            ? a.GetString() ?? string.Empty
            : string.Empty;
        int? generation = frame.TryGetProperty("generation", out JsonElement g) && g.TryGetInt32(out int parsedGen) && parsedGen >= 0
            ? parsedGen
            : null;

        bool routed = false;
        await _sessionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_setup is not null && _endpointGateway is not null)
            {
                IBattleCommand? command = CreateOneShotBattleCommand(action, _setup.FirstFlagshipId, _activeWeaponId);
                if (command is not null)
                {
                    DomainResult submit = _endpointGateway.SubmitUserMessage(
                        "ws-pilot",
                        _setup.Session.Id,
                        new SubmitFleetCommandMessage(_setup.FirstFleetId, command, generation));
                    routed = submit.IsSuccess;
                }
            }
        }
        finally
        {
            _ = _sessionGate.Release();
        }

        _ = outbound.Writer.TryWrite(JsonSerializer.Serialize(new { type = "commandAck", action, routed, generation }, WebJsonOptions));
    }

    private async Task HandleWsWeaponAsync(JsonElement frame, Channel<string> outbound, CancellationToken cancellationToken)
    {
        string rawId = frame.TryGetProperty("id", out JsonElement idProp) && idProp.ValueKind == JsonValueKind.String
            ? idProp.GetString() ?? string.Empty
            : string.Empty;
        bool ok = false;
        string? broadcastJson = null;

        await _sessionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (WebWeaponMap.TryGetValue(rawId, out WeaponTypeId weaponId)
                && _root.WeaponCatalog.TryGet(weaponId, out WeaponType? weapon))
            {
                _activeWeaponId = weapon.Id;
                _humanPilot?.SetActiveWeapon(weapon.Id, weapon.CooldownTicks);
                ok = true;
                if (_latestRadar is not null)
                {
                    broadcastJson = JsonSerializer.Serialize(BuildStatePayload(_latestRadar, []), WebJsonOptions);
                }
            }
        }
        finally
        {
            _ = _sessionGate.Release();
        }

        if (broadcastJson is not null)
        {
            BroadcastSseJson(broadcastJson);
        }

        _ = outbound.Writer.TryWrite(JsonSerializer.Serialize(new { type = "weaponAck", ok, weaponId = _activeWeaponId.Value }, WebJsonOptions));
    }

    private static IBattleCommand? CreateOneShotBattleCommand(string action, ShipId shipId, WeaponTypeId activeWeapon)
    {
        if (string.Equals(action, "move", StringComparison.OrdinalIgnoreCase))
        {
            return MoveShipCommand.Create(shipId).Value;
        }

        if (string.Equals(action, "left", StringComparison.OrdinalIgnoreCase))
        {
            return RotateShipCommand.Create(shipId, RotationDirection.CounterClockwise, 1).Value;
        }

        if (string.Equals(action, "right", StringComparison.OrdinalIgnoreCase))
        {
            return RotateShipCommand.Create(shipId, RotationDirection.Clockwise, 1).Value;
        }

        if (string.Equals(action, "fire", StringComparison.OrdinalIgnoreCase))
        {
            return LaunchMissileCommand.Create(shipId, activeWeapon).Value;
        }

        if (string.Equals(action, "hold", StringComparison.OrdinalIgnoreCase))
        {
            return NullBattleCommand.Create(shipId).Value;
        }

        return null;
    }

    private async Task HandleInputStateAsync(HttpListenerContext context, CancellationToken cancellationToken)
    {
        bool thrust = string.Equals(context.Request.QueryString["thrust"], "1", StringComparison.Ordinal);
        bool turnLeft = string.Equals(context.Request.QueryString["left"], "1", StringComparison.Ordinal);
        bool turnRight = string.Equals(context.Request.QueryString["right"], "1", StringComparison.Ordinal);
        bool fire = string.Equals(context.Request.QueryString["fire"], "1", StringComparison.Ordinal);
        string inputClient = context.Request.QueryString["client"] ?? string.Empty;
        bool hasSeq = long.TryParse(
            context.Request.QueryString["seq"],
            NumberStyles.Integer,
            CultureInfo.InvariantCulture,
            out long seq);
        RealTimePilotIntent intent = new(thrust, turnLeft, turnRight, fire);
        bool anyPressed = thrust || turnLeft || turnRight || fire;

        // Fast-path lock-free intent update during active combat (zero waiting on _sessionGate / BattleWorker!)
        RealTimePilotCommandSource? fastPilot = Volatile.Read(ref _humanPilot);
        bool isHuman = Volatile.Read(ref _humanControlled);
        bool accepted = false;
        if (isHuman && fastPilot is not null)
        {
            accepted = fastPilot.TryUpdateSequencedIntent(inputClient, hasSeq ? seq : null, intent);
        }

        (string? broadcastJson, BattleSessionCompletedEvent? completedEvent) = (null, null);
        if (accepted && anyPressed && Volatile.Read(ref _waitingFirstInput))
        {
            await _sessionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_humanControlled && _waitingFirstInput && ReferenceEquals(_humanPilot, fastPilot))
                {
                    Volatile.Write(ref _waitingFirstInput, false);
                    _lastBanner = "Полёт начат! Маневрируй (W/A/D или Ц/Ф/В) и стреляй (Space/А) на ходу!";
                    (broadcastJson, completedEvent) = await StepSingleTickUnderLockAsync(cancellationToken).ConfigureAwait(false);
                }
            }
            finally
            {
                _ = _sessionGate.Release();
            }
        }

        await FinalizeStepBroadcastAndAutoPublishAsync(broadcastJson, completedEvent, cancellationToken).ConfigureAwait(false);

        await WriteTextResponseAsync(context.Response, 200, "application/json; charset=utf-8", "{\"ok\":true}")
            .ConfigureAwait(false);
    }

    private async Task HandleOneShotCommandAsync(HttpListenerContext context, CancellationToken cancellationToken)
    {
        string action = context.Request.QueryString["action"] ?? string.Empty;
        bool accepted = false;
        (string? broadcastJson, BattleSessionCompletedEvent? completedEvent) = (null, null);

        await _sessionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_humanControlled
                && _humanPilot is not null
                && _oneShotHandlers.TryGetValue(action, out Action<RealTimePilotCommandSource>? handler))
            {
                handler(_humanPilot);
                accepted = true;
                if (_waitingFirstInput)
                {
                    Volatile.Write(ref _waitingFirstInput, false);
                    _lastBanner = "Полёт начат! Маневрируй (W/A/D или Ц/Ф/В) и стреляй (Space/А) на ходу!";
                }

                if (!_realTimeRunning)
                {
                    (broadcastJson, completedEvent) = await StepSingleTickUnderLockAsync(cancellationToken).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            _ = _sessionGate.Release();
        }

        await FinalizeStepBroadcastAndAutoPublishAsync(broadcastJson, completedEvent, cancellationToken).ConfigureAwait(false);

        string responseJson = JsonSerializer.Serialize(new { accepted, action }, WebJsonOptions);
        await WriteTextResponseAsync(context.Response, 200, "application/json; charset=utf-8", responseJson)
            .ConfigureAwait(false);
    }

    private async Task HandleSelectWeaponAsync(HttpListenerContext context, CancellationToken cancellationToken)
    {
        string rawId = context.Request.QueryString["id"] ?? string.Empty;
        object payload;
        string? broadcastJson = null;

        await _sessionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!WebWeaponMap.TryGetValue(rawId, out WeaponTypeId weaponId)
                || !_root.WeaponCatalog.TryGet(weaponId, out WeaponType? weapon))
            {
                payload = new
                {
                    ok = false,
                    message = "Неизвестное оружие. Используй rapid-plasma, rt-laser или rt-torpedo.",
                };
            }
            else
            {
                _activeWeaponId = weapon.Id;
                _humanPilot?.SetActiveWeapon(weapon.Id, weapon.CooldownTicks);
                _lastBanner = string.Create(
                    CultureInfo.InvariantCulture,
                    $"Оружие переключено: {weapon.Name} (Урон {weapon.Damage}, Скор. {weapon.MissileSpeed:F1}, КД {weapon.CooldownTicks} тик.)");
                if (_latestRadar is not null)
                {
                    broadcastJson = JsonSerializer.Serialize(BuildStatePayload(_latestRadar, []), WebJsonOptions);
                }

                payload = new
                {
                    ok = true,
                    weaponId = weapon.Id.Value,
                    name = weapon.Name,
                    damage = weapon.Damage,
                    speed = weapon.MissileSpeed,
                    cooldown = weapon.CooldownTicks,
                };
            }
        }
        finally
        {
            _ = _sessionGate.Release();
        }

        if (broadcastJson is not null)
        {
            BroadcastSseJson(broadcastJson);
        }

        string json = JsonSerializer.Serialize(payload, WebJsonOptions);
        await WriteTextResponseAsync(context.Response, 200, "application/json; charset=utf-8", json)
            .ConfigureAwait(false);
    }

    private async Task HandleMigrateAsync(HttpListenerContext context, CancellationToken cancellationToken)
    {
        string? requestedTarget = context.Request.QueryString["target"];
        object payload;
        string? broadcastJson = null;

        await _sessionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_server is null || _proxy is null)
            {
                payload = new { ok = false, message = "Server not initialized." };
            }
            else
            {
                IReadOnlyList<string> workers = _server.WorkerIds;
                string currentWorkerId = _proxy.CurrentWorkerId;
                if (workers.Count < 2)
                {
                    payload = new
                    {
                        ok = false,
                        message = "Для переноса потока нужно минимум 2 воркера (добавь +Worker).",
                        workers,
                    };
                }
                else
                {
                    string nextWorkerId;
                    if (!string.IsNullOrWhiteSpace(requestedTarget)
                        && !string.Equals(requestedTarget, currentWorkerId, StringComparison.Ordinal)
                        && workers.Contains(requestedTarget, StringComparer.Ordinal))
                    {
                        nextWorkerId = requestedTarget;
                    }
                    else
                    {
                        int currentIndex = 0;
                        for (int idx = 0; idx < workers.Count; idx++)
                        {
                            if (string.Equals(workers[idx], currentWorkerId, StringComparison.Ordinal))
                            {
                                currentIndex = idx;
                                break;
                            }
                        }

                        nextWorkerId = workers[(currentIndex + 1) % workers.Count];
                    }

                    BattleWorker targetWorker = _server.GetWorker(nextWorkerId);
                    DomainResult<BattleSessionMigratedEvent> result = await _proxy
                        .MigrateToAsync(targetWorker, cancellationToken)
                        .ConfigureAwait(false);

                    if (result.IsSuccess)
                    {
                        _activeWorkerId = nextWorkerId;
                        BattleSessionMigratedEvent ev = result.Value;
                        _lastBanner = string.Create(
                            CultureInfo.InvariantCulture,
                            $"Живой перенос потока: {ev.FromWorkerId} (T#{ev.FromThreadId}) -> {ev.ToWorkerId} (T#{ev.ToThreadId}) на тике {ev.AtTick}!");
                        payload = new
                        {
                            ok = true,
                            fromWorker = ev.FromWorkerId,
                            toWorker = ev.ToWorkerId,
                            fromThreadId = ev.FromThreadId,
                            toThreadId = ev.ToThreadId,
                            generation = ev.Generation,
                            workers = _server.WorkerIds,
                        };

                        _latestRadar = await _proxy.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
                        broadcastJson = JsonSerializer.Serialize(BuildStatePayload(_latestRadar, []), WebJsonOptions);
                    }
                    else
                    {
                        payload = new { ok = false, message = result.Error.Message, workers = _server.WorkerIds };
                    }
                }
            }
        }
        finally
        {
            _ = _sessionGate.Release();
        }

        if (broadcastJson is not null)
        {
            BroadcastSseJson(broadcastJson);
        }

        string json = JsonSerializer.Serialize(payload, WebJsonOptions);
        await WriteTextResponseAsync(context.Response, 200, "application/json; charset=utf-8", json)
            .ConfigureAwait(false);
    }

    private async Task HandleWorkerScaleAsync(HttpListenerContext context, CancellationToken cancellationToken)
    {
        string op = context.Request.QueryString["op"] ?? string.Empty;
        string? requestedWorkerId = context.Request.QueryString["workerId"];
        object payload;
        string? broadcastJson = null;

        await _sessionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_server is null || _proxy is null)
            {
                payload = new { ok = false, message = "Server not initialized." };
            }
            else if (string.Equals(op, "add", StringComparison.OrdinalIgnoreCase))
            {
                IReadOnlyList<string> beforeWorkers = _server.WorkerIds;
                if (beforeWorkers.Count >= MaxWorkerPoolSize)
                {
                    payload = new
                    {
                        ok = false,
                        message = string.Create(CultureInfo.InvariantCulture, $"Достигнут лимит пула воркеров ({MaxWorkerPoolSize})."),
                        workers = beforeWorkers,
                    };
                }
                else
                {
                    string newWorkerId = AllocateNextWorkerId(beforeWorkers);
                    _ = _server.AddWorker(newWorkerId);
                    IReadOnlyList<string> afterWorkers = _server.WorkerIds;
                    _lastBanner = string.Create(
                        CultureInfo.InvariantCulture,
                        $"Пул масштабирован (+Worker): добавлен поток {newWorkerId} (всего воркеров: {afterWorkers.Count}).");
                    _latestRadar = await _proxy.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
                    broadcastJson = JsonSerializer.Serialize(BuildStatePayload(_latestRadar, []), WebJsonOptions);
                    payload = new
                    {
                        ok = true,
                        op = "add",
                        workerId = newWorkerId,
                        activeWorkerId = _proxy.CurrentWorkerId,
                        workers = afterWorkers,
                    };
                }
            }
            else if (string.Equals(op, "remove", StringComparison.OrdinalIgnoreCase))
            {
                IReadOnlyList<string> beforeWorkers = _server.WorkerIds;
                string targetWorkerId = !string.IsNullOrWhiteSpace(requestedWorkerId)
                    ? requestedWorkerId.Trim()
                    : beforeWorkers[beforeWorkers.Count - 1];
                bool wasActiveWorker = string.Equals(targetWorkerId, _proxy.CurrentWorkerId, StringComparison.Ordinal);

                DomainResult removeRes = await _server
                    .RemoveWorkerAsync(targetWorkerId, cancellationToken: cancellationToken)
                    .ConfigureAwait(false);

                if (removeRes.IsFailure)
                {
                    payload = new
                    {
                        ok = false,
                        op = "remove",
                        message = removeRes.Error.Message,
                        workers = _server.WorkerIds,
                    };
                }
                else
                {
                    _activeWorkerId = _proxy.CurrentWorkerId;
                    IReadOnlyList<string> afterWorkers = _server.WorkerIds;
                    _lastBanner = wasActiveWorker
                        ? string.Create(
                            CultureInfo.InvariantCulture,
                            $"SoftStop & эвакуация: воркер {targetWorkerId} снят, бой автоматически эвакуирован на {_activeWorkerId} (T#{_proxy.LastExecutedThreadId}, G{_proxy.MigrationGeneration})!")
                        : string.Create(
                            CultureInfo.InvariantCulture,
                            $"Пул уменьшен (-Worker): воркер {targetWorkerId} остановлен (всего воркеров: {afterWorkers.Count}).");
                    _latestRadar = await _proxy.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
                    broadcastJson = JsonSerializer.Serialize(BuildStatePayload(_latestRadar, []), WebJsonOptions);
                    payload = new
                    {
                        ok = true,
                        op = "remove",
                        removedWorkerId = targetWorkerId,
                        evacuated = wasActiveWorker,
                        activeWorkerId = _activeWorkerId,
                        threadId = _proxy.LastExecutedThreadId,
                        generation = _proxy.MigrationGeneration,
                        workers = afterWorkers,
                    };
                }
            }
            else
            {
                payload = new { ok = false, message = "Unknown scale operation. Use op=add or op=remove." };
            }
        }
        finally
        {
            _ = _sessionGate.Release();
        }

        if (broadcastJson is not null)
        {
            BroadcastSseJson(broadcastJson);
        }

        string json = JsonSerializer.Serialize(payload, WebJsonOptions);
        await WriteTextResponseAsync(context.Response, 200, "application/json; charset=utf-8", json)
            .ConfigureAwait(false);
    }

    private async Task HandleLiveSnapshotRestoreAsync(HttpListenerContext context, CancellationToken cancellationToken)
    {
        object payload;
        string? broadcastJson = null;

        await _sessionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_server is null || _proxy is null || _setup is null)
            {
                payload = new { ok = false, message = "Server not initialized." };
            }
            else
            {
                SectorRadarSnapshot radarBefore = await _proxy.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
                string radarBeforeJson = JsonSerializer.Serialize(radarBefore);
                int capturedTick = radarBefore.TickNumber;
                SessionId sessionId = _setup.Session.Id;
                BattleSessionBlueprint blueprint = _setup.Blueprint;

                BattleEndpointGateway endpoint = _endpointGateway ?? _root.CreateEndpointGateway(_server);
                ServerExecutionSnapshot capturedSnapshot = await endpoint
                    .ExecuteGracefulShutdownAndSnapshotAsync(cancellationToken)
                    .ConfigureAwait(false);

                string compactJson = JsonSerializer.Serialize(capturedSnapshot);
                string prettyJson = JsonSerializer.Serialize(capturedSnapshot, PrettyJsonOptions);
                ServerExecutionSnapshot deserialized = JsonSerializer.Deserialize<ServerExecutionSnapshot>(compactJson)
                    ?? throw new InvalidOperationException("Failed to deserialize live server snapshot.");

                AssembledBattleSetup? rebuiltSetup = null;
                RestoredBattleSessionRegistration Restorer(GameExecutionSnapshot gameSnap)
                {
                    AssembledBattleSetup assembled = _root.AssembleSessionFromBlueprint(
                        blueprint,
                        gameSnap.Config.Seed,
                        gameSnap.Config.MaxTicks,
                        gameSnap.Config.IsRated);
                    rebuiltSetup = assembled;
                    return new RestoredBattleSessionRegistration(assembled.Session, assembled.FleetCommandSources);
                }

                BattleExecutionServer restoredServer = await BattleExecutionServer
                    .RestoreFromSnapshotAsync(
                        deserialized,
                        Restorer,
                        _root.TimeProvider,
                        CreateArenaWorkerOptions(),
                        cancellationToken)
                    .ConfigureAwait(false);

                if (!restoredServer.TryGetSessionRunner(sessionId, out IBattleSessionRunner? runner)
                    || runner is not BattleSessionExecutionProxy restoredProxy
                    || rebuiltSetup is null)
                {
                    restoredServer.Dispose();
                    throw new InvalidOperationException("Restored live battle proxy was not registered.");
                }

                // Dispose previous server handles strictly AFTER replacement server is successfully restored.
                _routedHandle?.Dispose();
                _server.Dispose();

                _server = restoredServer;
                _endpointGateway = _root.CreateEndpointGateway(restoredServer);
                _setup = rebuiltSetup;
                _proxy = restoredProxy;
                _routedHandle = radarBefore.Status == BattleSessionStatus.Running
                    ? _root.BindRestoredRoutedSession(restoredProxy, rebuiltSetup, restoredServer)
                    : null;
                _activeWorkerId = restoredProxy.CurrentWorkerId;
                _serverInstance++;

                SectorRadarSnapshot radarAfter = await _proxy.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
                string radarAfterJson = JsonSerializer.Serialize(radarAfter);
                bool bitExactMatch = string.Equals(radarBeforeJson, radarAfterJson, StringComparison.Ordinal);

                _latestRadar = radarAfter;
                _latestTickEvents = [];
                _lastBanner = string.Create(
                    CultureInfo.InvariantCulture,
                    $"JSON-снимок ({compactJson.Length} байт) -> Сервер #{_serverInstance} восстановлен на тике {radarAfter.TickNumber} ({_activeWorkerId} T#{_proxy.LastExecutedThreadId}) | Bit-Exact: {(bitExactMatch ? "100% ДА" : "НЕТ")}!");

                broadcastJson = JsonSerializer.Serialize(BuildStatePayload(_latestRadar, []), WebJsonOptions);
                payload = new
                {
                    ok = true,
                    serverInstance = _serverInstance,
                    capturedTick,
                    restoredTick = radarAfter.TickNumber,
                    status = radarAfter.Status.ToString(),
                    workerId = _activeWorkerId,
                    threadId = _proxy.LastExecutedThreadId,
                    generation = _proxy.MigrationGeneration,
                    workers = _server.WorkerIds,
                    bitExactMatch,
                    jsonBytes = compactJson.Length,
                    prettyJson,
                };
            }
        }
        finally
        {
            _ = _sessionGate.Release();
        }

        if (broadcastJson is not null)
        {
            BroadcastSseJson(broadcastJson);
        }

        string responseJson = JsonSerializer.Serialize(payload, WebJsonOptions);
        await WriteTextResponseAsync(context.Response, 200, "application/json; charset=utf-8", responseJson)
            .ConfigureAwait(false);
    }

    private async Task HandleReferenceSnapshotDemoAsync(HttpListenerContext context, CancellationToken cancellationToken)
    {
        using SpaceBattleCompositionRoot demoRoot = new(_root.TimeProvider);
        using StringWriter logWriter = new(CultureInfo.InvariantCulture);
        TournamentDemoFacade facade = new(demoRoot, logWriter);

        (SectorRadarSnapshot referenceFinal, SectorRadarSnapshot restoredFinal, int snapshotJsonLength) = await facade
            .RunJsonSnapshotAndRestoreDemoAsync(withRulePlugins: true, cancellationToken)
            .ConfigureAwait(false);

        bool bitExactMatch = string.Equals(
            JsonSerializer.Serialize(referenceFinal),
            JsonSerializer.Serialize(restoredFinal),
            StringComparison.Ordinal);

        string json = JsonSerializer.Serialize(
            new
            {
                ok = true,
                splitTick = 10,
                referenceTick = referenceFinal.TickNumber,
                restoredTick = restoredFinal.TickNumber,
                referenceOutcome = referenceFinal.Outcome.Status.ToString(),
                restoredOutcome = restoredFinal.Outcome.Status.ToString(),
                bitExactMatch,
                jsonBytes = snapshotJsonLength,
                log = logWriter.ToString().Trim(),
            },
            WebJsonOptions);

        await WriteTextResponseAsync(context.Response, 200, "application/json; charset=utf-8", json)
            .ConfigureAwait(false);
    }

    private async Task HandleTwoProcessMigrationAsync(HttpListenerContext context, CancellationToken cancellationToken)
    {
        int seed = ParseIntOrDefault(context.Request.QueryString["seed"], defaultValue: 4242, minValue: 1, maxValue: 999999);
        int splitTick = ParseIntOrDefault(context.Request.QueryString["splitTick"], defaultValue: 10, minValue: 1, maxValue: 20);
        CrossProcessMigrationVerification verification = await CrossProcessMigrationRunner
            .SpawnTwoProcessMigrationDemoAsync(seed, splitTick, maxTicks: 24, cancellationToken)
            .ConfigureAwait(false);

        string json = JsonSerializer.Serialize(
            new
            {
                ok = true,
                sourceProcessId = verification.SourceProcessId,
                targetProcessId = verification.TargetProcessId,
                differentOsProcesses = verification.DifferentOsProcesses,
                seed = verification.Seed,
                splitTick = verification.SplitTick,
                finalTick = verification.FinalTick,
                finalOutcome = verification.FinalOutcome,
                snapshotJsonBytes = verification.SnapshotJsonBytes,
                splitRadarMatched = verification.SplitRadarMatched,
                finalBitExactMatch = verification.FinalBitExactMatch,
                finalRadarSha256 = verification.FinalRadarSha256,
            },
            WebJsonOptions);

        await WriteTextResponseAsync(context.Response, 200, "application/json; charset=utf-8", json)
            .ConfigureAwait(false);
    }

    private async Task HandleEndpointBenchmarkAsync(HttpListenerContext context, CancellationToken cancellationToken)
    {
        int messages = ParseIntOrDefault(context.Request.QueryString["messages"], defaultValue: 1200, minValue: 100, maxValue: 10000);
        int sessions = ParseIntOrDefault(context.Request.QueryString["sessions"], defaultValue: 8, minValue: 2, maxValue: 16);
        int workers = ParseIntOrDefault(context.Request.QueryString["workers"], defaultValue: 3, minValue: 2, maxValue: 8);

        EndpointBenchmarkReport report = await EndpointLoadBenchmark
            .RunAsync(messages, sessions, workers, cancellationToken)
            .ConfigureAwait(false);

        string json = JsonSerializer.Serialize(
            new
            {
                ok = true,
                singleWorker = report.SingleWorker,
                multiWorker = report.MultiWorker,
                throughputRatio = report.ThroughputRatio,
                staleGenerationMessagesRejected = report.StaleGenerationMessagesRejected,
                summary = report.Summary,
            },
            WebJsonOptions);

        await WriteTextResponseAsync(context.Response, 200, "application/json; charset=utf-8", json)
            .ConfigureAwait(false);
    }

    private async Task HandleCoursePatternsAsync(HttpListenerContext context, CancellationToken cancellationToken)
    {
        _ = cancellationToken;
        int moveCost = ParseIntOrDefault(context.Request.QueryString["moveCost"], defaultValue: 3, minValue: 1, maxValue: 10);
        using SpaceBattleCompositionRoot isolatedRoot = new(_root.TimeProvider, _root.SeasonId);
        CoursePatternsReport report = CoursePatternsShowcase.ExecuteLiveVerification(isolatedRoot, moveCost);

        string json = JsonSerializer.Serialize(
            new
            {
                ok = true,
                hotReloadVersionBefore = report.HotReloadVersionBefore,
                hotReloadVersionAfter = report.HotReloadVersionAfter,
                fuelMoveCostAfterReload = report.FuelMoveCostAfterReload,
                scopedCommandRestoredPreviousScope = report.ScopedCommandRestoredPreviousScope,
                bridgeStopCancelledInO1 = report.BridgeStopCancelledInO1,
                twoPhaseCommitRolledBackOnFailure = report.TwoPhaseCommitRolledBackOnFailure,
                transactionStoreValueAfterRollback = report.TransactionStoreValueAfterRollback,
                dynamicAdapterResult = report.DynamicAdapterResult,
                macroBuilderReplicas = report.MacroBuilderReplicas,
                ioCMacroCommandSteps = report.IoCMacroCommandSteps,
                summary = report.Summary,
            },
            WebJsonOptions);

        await WriteTextResponseAsync(context.Response, 200, "application/json; charset=utf-8", json)
            .ConfigureAwait(false);
    }

    private async Task HandleOcpCompareAsync(HttpListenerContext context, CancellationToken cancellationToken)
    {
        _ = cancellationToken;
        int seed = ParseIntOrDefault(context.Request.QueryString["seed"], defaultValue: 777, minValue: 1, maxValue: 999999);
        int maxTicks = ParseIntOrDefault(context.Request.QueryString["maxTicks"], defaultValue: 40, minValue: 10, maxValue: 120);

        using SpaceBattleCompositionRoot compareRoot = new(_root.TimeProvider);
        PlayerId firstPlayer = compareRoot.CreateNamedPlayerId("hunter-alpha");
        PlayerId secondPlayer = compareRoot.CreateNamedPlayerId("sniper-omega");

        AssembledBattleSetup pureSetup = compareRoot.CreateStandardDuelSetup(
            SessionId.New(),
            seed,
            maxTicks,
            withRulePlugins: false,
            firstPlayerId: firstPlayer,
            secondPlayerId: secondPlayer,
            firstBotFactory: static () => new HunterBot(SpaceBattleCompositionRoot.PlasmaTorpedoId),
            secondBotFactory: static () => new SniperBot(SpaceBattleCompositionRoot.PulseLaserId));

        AssembledBattleSetup pluginSetup = compareRoot.CreateStandardDuelSetup(
            SessionId.New(),
            seed,
            maxTicks,
            withRulePlugins: true,
            firstPlayerId: firstPlayer,
            secondPlayerId: secondPlayer,
            firstBotFactory: static () => new HunterBot(SpaceBattleCompositionRoot.PlasmaTorpedoId),
            secondBotFactory: static () => new SniperBot(SpaceBattleCompositionRoot.PulseLaserId));

        while (pureSetup.Session.Status == BattleSessionStatus.Running)
        {
            _ = pureSetup.Session.StepTick();
        }

        while (pluginSetup.Session.Status == BattleSessionStatus.Running)
        {
            _ = pluginSetup.Session.StepTick();
        }

        SectorRadarSnapshot pureFinal = pureSetup.Session.CaptureRadarSnapshot();
        SectorRadarSnapshot pluginFinal = pluginSetup.Session.CaptureRadarSnapshot();
        RuleTelemetrySnapshot? ruleSnap = pluginSetup.RuleBundle?.CaptureLatestSnapshot();

        bool diverged = !string.Equals(
            JsonSerializer.Serialize(pureFinal.Fleets),
            JsonSerializer.Serialize(pluginFinal.Fleets),
            StringComparison.Ordinal)
            || pureFinal.TickNumber != pluginFinal.TickNumber
            || pureFinal.Outcome.Status != pluginFinal.Outcome.Status;

        string json = JsonSerializer.Serialize(
            new
            {
                ok = true,
                seed,
                maxTicks,
                diverged,
                pureCore = BuildOcpRunSummary(compareRoot, pureFinal, ruleSnap: null),
                withPlugins = BuildOcpRunSummary(compareRoot, pluginFinal, ruleSnap),
            },
            WebJsonOptions);

        await WriteTextResponseAsync(context.Response, 200, "application/json; charset=utf-8", json)
            .ConfigureAwait(false);
    }

    private async Task HandleTournamentStateAsync(HttpListenerContext context, CancellationToken cancellationToken)
    {
        (bool hasCompleted, bool published, string? arenaSummary) = await CaptureArenaCompletionSummaryAsync(cancellationToken)
            .ConfigureAwait(false);

        object statePayload;
        await _tournamentGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            statePayload = BuildTournamentStatePayloadUnderLock(hasCompleted, published, arenaSummary);
        }
        finally
        {
            _ = _tournamentGate.Release();
        }

        string json = JsonSerializer.Serialize(statePayload, WebJsonOptions);
        await WriteTextResponseAsync(context.Response, 200, "application/json; charset=utf-8", json)
            .ConfigureAwait(false);
    }

    private async Task HandleTournamentMiniAsync(HttpListenerContext context, CancellationToken cancellationToken)
    {
        (bool hasCompleted, bool published, string? arenaSummary) = await CaptureArenaCompletionSummaryAsync(cancellationToken)
            .ConfigureAwait(false);

        object payload;
        await _tournamentGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_root.Leaderboard.Status == SeasonStatus.Closed)
            {
                ResetTournamentStateUnderLock();
                AppendTournamentLog("Предыдущий сезон был закрыт -> автоматически открыт новый сезон.");
            }

            PlayerId[] players =
            [
                _root.CreateNamedPlayerId("ace-vega"),
                _root.CreateNamedPlayerId("cmdr-orion"),
                _root.CreateNamedPlayerId("pilot-lyra"),
                _root.CreateNamedPlayerId("admiral-cygnus"),
            ];

            (int First, int Second, int Seed)[] fixtures =
            [
                (0, 1, 1001),
                (2, 3, 1002),
                (0, 2, 1003),
                (1, 3, 1004),
                (0, 3, 1005),
                (1, 2, 1006),
            ];

            using BattleExecutionServer tournamentServer = new(_root.TimeProvider, initialWorkerCount: 2);
            List<BattleSessionCompletedEvent> completedEvents = [];

            for (int index = 0; index < fixtures.Length; index++)
            {
                (int firstIdx, int secondIdx, int matchSeed) = fixtures[index];
                Func<IBotCommandSource> secondFactory = index % 2 == 0
                    ? static () => new KiterBot(SpaceBattleCompositionRoot.PulseLaserId)
                    : static () => new SniperBot(SpaceBattleCompositionRoot.PlasmaTorpedoId);

                AssembledBattleSetup setup = _root.CreateStandardDuelSetup(
                    SessionId.New(),
                    matchSeed + (_tournamentSeasonNumber * 100),
                    maxTicks: 45,
                    withRulePlugins: true,
                    firstPlayerId: players[firstIdx],
                    secondPlayerId: players[secondIdx],
                    firstBotFactory: static () => new HunterBot(SpaceBattleCompositionRoot.PlasmaTorpedoId),
                    secondBotFactory: secondFactory,
                    isRated: true);

                using RoutedSessionHandle handle = await _root
                    .RegisterRoutedGameAsync(tournamentServer, setup, cancellationToken: cancellationToken)
                    .ConfigureAwait(false);

                BattleSessionCompletedEvent? completed = null;
                while (completed is null)
                {
                    DomainResult<TickExecutionReport> step = await handle.Proxy
                        .StepTickAsync(cancellationToken)
                        .ConfigureAwait(false);
                    if (step.IsFailure)
                    {
                        break;
                    }

                    completed = step.Value.CompletedEvent;
                    if (step.Value.Status != BattleSessionStatus.Running)
                    {
                        break;
                    }
                }

                if (completed is not null)
                {
                    completedEvents.Add(completed);
                }
            }

            Task[] publishTasks = completedEvents
                .Select(evt => Task.Run(() => _root.EventBus.PublishAsync(evt, cancellationToken), cancellationToken))
                .ToArray();
            await Task.WhenAll(publishTasks).ConfigureAwait(false);

            int duplicatesInRun = 0;
            if (completedEvents.Count > 0)
            {
                _lastTournamentEvent = completedEvents[0];
                int reportsBeforeDuplicate = _root.TournamentConsumer.Reports.Count;
                await _root.EventBus.PublishAsync(completedEvents[0], cancellationToken).ConfigureAwait(false);
                if (_root.TournamentConsumer.Reports.Count > reportsBeforeDuplicate
                    && _root.TournamentConsumer.Reports[reportsBeforeDuplicate].Outcome == BattleSessionProcessingOutcome.SkippedDuplicateSession)
                {
                    duplicatesInRun = 1;
                    _tournamentDuplicatesSkipped++;
                }
            }

            AppendTournamentLog(string.Create(
                CultureInfo.InvariantCulture,
                $"Мини-турнир: сыграно {completedEvents.Count} матчей на 2 воркерах, опубликованы параллельно (OrderedLock + DeadlockFreeLeaderboardProxy), дубль отброшен: {duplicatesInRun}."));

            payload = new
            {
                ok = true,
                matchesExecuted = completedEvents.Count,
                duplicatesSkippedInRun = duplicatesInRun,
                message = string.Create(
                    CultureInfo.InvariantCulture,
                    $"Мини-турнир завершён ({completedEvents.Count} матчей, Elo обновлён, проверка идемпотентности пройдена)."),
                state = BuildTournamentStatePayloadUnderLock(hasCompleted, published, arenaSummary),
            };
        }
        finally
        {
            _ = _tournamentGate.Release();
        }

        string json = JsonSerializer.Serialize(payload, WebJsonOptions);
        await WriteTextResponseAsync(context.Response, 200, "application/json; charset=utf-8", json)
            .ConfigureAwait(false);
    }

    private async Task HandleTournamentPublishArenaAsync(HttpListenerContext context, CancellationToken cancellationToken)
    {
        BattleSessionCompletedEvent? arenaEvent;
        string? arenaSummary;
        await _sessionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            arenaEvent = _lastCompletedArenaEvent;
            arenaSummary = FormatArenaCompletedSummary(arenaEvent);
        }
        finally
        {
            _ = _sessionGate.Release();
        }

        object payload;
        bool markPublished = false;
        await _tournamentGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (arenaEvent is null)
            {
                payload = new
                {
                    ok = false,
                    message = "Бой на Арене ещё не завершён. Доиграй матч или включи «Демо 2×2 (Боты)».",
                    state = BuildTournamentStatePayloadUnderLock(false, false, null),
                };
            }
            else if (_root.Leaderboard.Status == SeasonStatus.Closed)
            {
                payload = new
                {
                    ok = false,
                    message = "Сезон закрыт (5.4). Нажми «Новый сезон», чтобы опубликовать бой Арены.",
                    state = BuildTournamentStatePayloadUnderLock(true, _arenaMatchPublished, arenaSummary),
                };
            }
            else if (arenaEvent.SeasonId != _root.SeasonId)
            {
                AppendTournamentLog(string.Create(
                    CultureInfo.InvariantCulture,
                    $"Проверка SeasonId: бой Арены ({arenaEvent.SeasonId.Value}) не относится к текущему сезону ({_root.SeasonId.Value}) – отклонён."));
                payload = new
                {
                    ok = false,
                    message = string.Create(
                        CultureInfo.InvariantCulture,
                        $"Бой Арены принадлежит сезону {arenaEvent.SeasonId.Value}, а сейчас открыт {_root.SeasonId.Value}. Начни новый бой Арены!"),
                    state = BuildTournamentStatePayloadUnderLock(true, _arenaMatchPublished, arenaSummary),
                };
            }
            else
            {
                int reportsBefore = _root.TournamentConsumer.Reports.Count;
                await _root.EventBus.PublishAsync(arenaEvent, cancellationToken).ConfigureAwait(false);
                _lastTournamentEvent = arenaEvent;

                BattleSessionProcessingReport report = _root.TournamentConsumer.Reports[reportsBefore];
                if (report.Outcome == BattleSessionProcessingOutcome.SkippedDuplicateSession)
                {
                    _tournamentDuplicatesSkipped++;
                    AppendTournamentLog(string.Create(
                        CultureInfo.InvariantCulture,
                        $"Идемпотентность (Арена): повтор события {arenaEvent.SessionId.Value.ToString("N")[..8]} отклонён -> SkippedDuplicateSession."));
                    payload = new
                    {
                        ok = true,
                        outcome = report.Outcome.ToString(),
                        message = "Повторная публикация боя Арены корректно проигнорирована (SkippedDuplicateSession – идемпотентность!).",
                        state = BuildTournamentStatePayloadUnderLock(true, true, arenaSummary),
                    };
                }
                else
                {
                    markPublished = true;
                    string firstName = _root.ResolvePlayerCallsign(arenaEvent.FirstPlayerId);
                    string secondName = _root.ResolvePlayerCallsign(arenaEvent.SecondPlayerId);
                    AppendTournamentLog(string.Create(
                        CultureInfo.InvariantCulture,
                        $"Бой Арены ({firstName} vs {secondName}) учтён в Контексте 5 -> {report.Outcome}."));
                    payload = new
                    {
                        ok = true,
                        outcome = report.Outcome.ToString(),
                        message = string.Create(
                            CultureInfo.InvariantCulture,
                            $"Бой Арены ({firstName} vs {secondName}) опубликован в Турнир -> Elo и Top-100 обновлены!"),
                        state = BuildTournamentStatePayloadUnderLock(true, true, arenaSummary),
                    };
                }
            }
        }
        finally
        {
            _ = _tournamentGate.Release();
        }

        if (markPublished)
        {
            string? broadcastJson = null;
            await _sessionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                _arenaMatchPublished = true;
                if (_latestRadar is not null)
                {
                    broadcastJson = JsonSerializer.Serialize(BuildStatePayload(_latestRadar, []), WebJsonOptions);
                }
            }
            finally
            {
                _ = _sessionGate.Release();
            }

            if (broadcastJson is not null)
            {
                BroadcastSseJson(broadcastJson);
            }
        }

        string json = JsonSerializer.Serialize(payload, WebJsonOptions);
        await WriteTextResponseAsync(context.Response, 200, "application/json; charset=utf-8", json)
            .ConfigureAwait(false);
    }

    private async Task HandleTournamentDuplicateAsync(HttpListenerContext context, CancellationToken cancellationToken)
    {
        (bool hasCompleted, bool published, string? arenaSummary) = await CaptureArenaCompletionSummaryAsync(cancellationToken)
            .ConfigureAwait(false);

        object payload;
        await _tournamentGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_lastTournamentEvent is null)
            {
                payload = new
                {
                    ok = false,
                    message = "Нет сохранённого события матча. Сначала запусти «Мини-турнир» или опубликуй бой Арены.",
                    state = BuildTournamentStatePayloadUnderLock(hasCompleted, published, arenaSummary),
                };
            }
            else
            {
                int reportsBefore = _root.TournamentConsumer.Reports.Count;
                await _root.EventBus.PublishAsync(_lastTournamentEvent, cancellationToken).ConfigureAwait(false);
                if (_root.TournamentConsumer.Reports.Count > reportsBefore)
                {
                    BattleSessionProcessingReport report = _root.TournamentConsumer.Reports[reportsBefore];
                    if (report.Outcome == BattleSessionProcessingOutcome.SkippedDuplicateSession)
                    {
                        _tournamentDuplicatesSkipped++;
                    }

                    AppendTournamentLog(string.Create(
                        CultureInfo.InvariantCulture,
                        $"Проверка идемпотентности (SessionId {_lastTournamentEvent.SessionId.Value.ToString("N")[..8]}): {report.Outcome}."));
                    payload = new
                    {
                        ok = true,
                        outcome = report.Outcome.ToString(),
                        message = string.Create(
                            CultureInfo.InvariantCulture,
                            $"Повторная доставка BattleSessionCompletedEvent -> {report.Outcome} (рейтинг не искажён!)."),
                        state = BuildTournamentStatePayloadUnderLock(hasCompleted, published, arenaSummary),
                    };
                }
                else
                {
                    payload = new
                    {
                        ok = false,
                        message = "Событие отклонено проверкой сезона (сезон закрыт или сменён).",
                        state = BuildTournamentStatePayloadUnderLock(hasCompleted, published, arenaSummary),
                    };
                }
            }
        }
        finally
        {
            _ = _tournamentGate.Release();
        }

        string json = JsonSerializer.Serialize(payload, WebJsonOptions);
        await WriteTextResponseAsync(context.Response, 200, "application/json; charset=utf-8", json)
            .ConfigureAwait(false);
    }

    private async Task HandleTournamentAntiWinTradingAsync(HttpListenerContext context, CancellationToken cancellationToken)
    {
        (bool hasCompleted, bool published, string? arenaSummary) = await CaptureArenaCompletionSummaryAsync(cancellationToken)
            .ConfigureAwait(false);

        object payload;
        await _tournamentGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_root.Leaderboard.Status == SeasonStatus.Closed)
            {
                ResetTournamentStateUnderLock();
                AppendTournamentLog("Сезон был закрыт -> автоматически открыт новый сезон для теста HS-10.");
            }

            PlayerId first = _root.CreateNamedPlayerId("ace-vega");
            PlayerId second = _root.CreateNamedPlayerId("cmdr-orion");
            int[] tickSequence = [35, 4, 35, 35, 35, 35, 35];
            List<object> matchResults = new(tickSequence.Length);

            for (int idx = 0; idx < tickSequence.Length; idx++)
            {
                int ticks = tickSequence[idx];
                DateTimeOffset occurredAt = _root.TimeProvider.GetUtcNow().AddSeconds(idx);
                BattleSessionCompletedEvent evt = BattleSessionCompletedEvent.CreateVictory(
                    SessionId.New(),
                    _root.SeasonId,
                    first,
                    second,
                    first,
                    isRated: true,
                    totalTicks: ticks,
                    occurredAtUtc: occurredAt);

                int reportsBefore = _root.TournamentConsumer.Reports.Count;
                await _root.EventBus.PublishAsync(evt, cancellationToken).ConfigureAwait(false);
                _lastTournamentEvent = evt;

                if (_root.TournamentConsumer.Reports.Count > reportsBefore)
                {
                    BattleSessionProcessingReport rep = _root.TournamentConsumer.Reports[reportsBefore];
                    AntiWinTradingEvaluation? eval = rep.AntiWinTradingEvaluation;
                    int delta = rep.FirstPlayerRatingUpdated?.AppliedDelta ?? 0;
                    double mult = eval?.GainMultiplier ?? 1.0;
                    bool shortPen = eval?.IsShortMatchPenaltyApplied ?? false;
                    bool freqPen = eval?.IsPairFrequencyPenaltyApplied ?? false;
                    int recentPair = eval?.RecentPairMatchCount ?? 0;

                    matchResults.Add(new
                    {
                        match = idx + 1,
                        ticks,
                        gainMultiplier = mult,
                        recentPairMatches = recentPair,
                        shortMatchPenalty = shortPen,
                        pairFrequencyPenalty = freqPen,
                        winnerDelta = delta,
                    });

                    AppendTournamentLog(string.Create(
                        CultureInfo.InvariantCulture,
                        $"HS-10 #{idx + 1} (ace-vega vs cmdr-orion, {ticks} тик.): x{mult:0.###}, delta={delta:+#;-#;0}{(shortPen ? " [SHORT<10]" : string.Empty)}{(freqPen ? " [PAIR-DAMP]" : string.Empty)}"));
                }
            }

            payload = new
            {
                ok = true,
                matches = matchResults,
                message = "HS-10 (Anti-Win-Trading): 7 матчей пары ace-vega vs cmdr-orion -> штраф <10 тиков (x0.0), экспоненциальный спад (x0.5 -> x0.25 -> x0.125) и блок на 7-м матче (x0.0)!",
                state = BuildTournamentStatePayloadUnderLock(hasCompleted, published, arenaSummary),
            };
        }
        finally
        {
            _ = _tournamentGate.Release();
        }

        string json = JsonSerializer.Serialize(payload, WebJsonOptions);
        await WriteTextResponseAsync(context.Response, 200, "application/json; charset=utf-8", json)
            .ConfigureAwait(false);
    }

    private async Task HandleTournamentHistoryAsync(HttpListenerContext context, CancellationToken cancellationToken)
    {
        string rawPlayerId = context.Request.QueryString["playerId"] ?? string.Empty;
        object payload;

        await _tournamentGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!Guid.TryParse(rawPlayerId, out Guid parsedGuid) || parsedGuid == Guid.Empty)
            {
                payload = new { ok = false, message = "Некорректный playerId для истории матчей." };
            }
            else
            {
                PlayerId playerId = PlayerId.From(parsedGuid);
                PlayerRatedMatchHistory? history = _root.ProfileRepository.ExecuteAtomic(
                    playerId,
                    repo =>
                    {
                        PlayerProfile? profile = repo.FindById(playerId);
                        return profile is null ? null : PlayerRatedMatchHistory.FromProfile(profile);
                    });
                if (history is null)
                {
                    payload = new { ok = false, message = "Профиль игрока пока не найден в текущем сезоне." };
                }
                else
                {
                    List<object> entries = new(history.Entries.Count);
                    for (int i = 0; i < history.Entries.Count; i++)
                    {
                        PlayerRatedMatchEntry entry = history.Entries[i];
                        entries.Add(new
                        {
                            sessionId = entry.SessionId.Value.ToString("N")[..8],
                            opponent = _root.ResolvePlayerCallsign(entry.OpponentId),
                            outcome = entry.Outcome.ToString(),
                            ratingBefore = entry.RatingBefore.Value,
                            ratingAfter = entry.RatingAfter.Value,
                            rawDelta = entry.RawDelta,
                            appliedDelta = entry.AppliedDelta,
                            multiplier = entry.AntiWinTradingMultiplier,
                            ticks = entry.TotalTicks,
                            occurredAtUtc = entry.OccurredAtUtc.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
                        });
                    }

                    payload = new
                    {
                        ok = true,
                        playerId = playerId.Value.ToString("D"),
                        callsign = _root.ResolvePlayerCallsign(playerId),
                        currentRating = history.CurrentRating.Value,
                        status = history.Status.ToString(),
                        frozenRating = history.FrozenRating?.Value,
                        totalMatches = history.TotalMatches,
                        wins = history.Wins,
                        losses = history.Losses,
                        draws = history.Draws,
                        entries,
                    };
                }
            }
        }
        finally
        {
            _ = _tournamentGate.Release();
        }

        string json = JsonSerializer.Serialize(payload, WebJsonOptions);
        await WriteTextResponseAsync(context.Response, 200, "application/json; charset=utf-8", json)
            .ConfigureAwait(false);
    }

    private async Task HandleTournamentDeactivateAsync(HttpListenerContext context, CancellationToken cancellationToken)
    {
        string rawPlayerId = context.Request.QueryString["playerId"] ?? string.Empty;
        (bool hasCompleted, bool published, string? arenaSummary) = await CaptureArenaCompletionSummaryAsync(cancellationToken)
            .ConfigureAwait(false);

        object payload;
        await _tournamentGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!Guid.TryParse(rawPlayerId, out Guid parsedGuid) || parsedGuid == Guid.Empty)
            {
                payload = new
                {
                    ok = false,
                    message = "Некорректный playerId для деактивации (Flow 5.3).",
                    state = BuildTournamentStatePayloadUnderLock(hasCompleted, published, arenaSummary),
                };
            }
            else
            {
                PlayerId playerId = PlayerId.From(parsedGuid);
                string callsign = _root.ResolvePlayerCallsign(playerId);
                DomainResult<PlayerDeactivationReport> result = _root.DeactivationService.RequestDeactivation(playerId);

                if (result.IsFailure)
                {
                    AppendTournamentLog(string.Create(
                        CultureInfo.InvariantCulture,
                        $"Flow 5.3 ({callsign}): отказ – {result.Error.Message}"));
                    payload = new
                    {
                        ok = false,
                        message = result.Error.Message,
                        state = BuildTournamentStatePayloadUnderLock(hasCompleted, published, arenaSummary),
                    };
                }
                else
                {
                    if (result.Value.FrozenRating is { } frozen && _root.Leaderboard.Status == SeasonStatus.Open)
                    {
                        _ = _root.Leaderboard.FreezeDeactivatedPlayer(
                            playerId,
                            frozen,
                            _root.TimeProvider.GetUtcNow());
                    }

                    bool isPending = result.Value.Status == PlayerProfileStatus.DeactivationRequested;
                    string logMsg = isPending
                        ? string.Create(CultureInfo.InvariantCulture, $"Flow 5.3: игрок {callsign} сейчас в активном бою -> DeactivationRequested (заморозка произойдёт автоматически по окончании боя!).")
                        : string.Create(CultureInfo.InvariantCulture, $"Flow 5.3: игрок {callsign} -> {result.Value.Status}, рейтинг заморожен ({result.Value.FrozenRating?.Value ?? 0}).");
                    AppendTournamentLog(logMsg);
                    payload = new
                    {
                        ok = true,
                        callsign,
                        status = result.Value.Status.ToString(),
                        frozenRating = result.Value.FrozenRating?.Value,
                        message = logMsg,
                        state = BuildTournamentStatePayloadUnderLock(hasCompleted, published, arenaSummary),
                    };
                }
            }
        }
        finally
        {
            _ = _tournamentGate.Release();
        }

        string json = JsonSerializer.Serialize(payload, WebJsonOptions);
        await WriteTextResponseAsync(context.Response, 200, "application/json; charset=utf-8", json)
            .ConfigureAwait(false);
    }

    private async Task HandleTournamentCloseSeasonAsync(HttpListenerContext context, CancellationToken cancellationToken)
    {
        (bool hasCompleted, bool published, string? arenaSummary) = await CaptureArenaCompletionSummaryAsync(cancellationToken)
            .ConfigureAwait(false);

        object payload;
        await _tournamentGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            DomainResult<SeasonFinalStandings> closeResult = _root.Leaderboard.CloseSeason(
                _root.SeasonId,
                _root.TimeProvider.GetUtcNow());

            if (closeResult.IsFailure)
            {
                payload = new
                {
                    ok = false,
                    message = closeResult.Error.Message,
                    state = BuildTournamentStatePayloadUnderLock(hasCompleted, published, arenaSummary),
                };
            }
            else
            {
                _closedSeasonStandings = closeResult.Value;
                string champion = closeResult.Value.Standings.Length > 0
                    ? _root.ResolvePlayerCallsign(closeResult.Value.Standings[0].PlayerId)
                    : "(нет участников)";
                AppendTournamentLog(string.Create(
                    CultureInfo.InvariantCulture,
                    $"Flow 5.4: сезон '{closeResult.Value.SeasonId.Value}' ЗАКРЫТ (v{closeResult.Value.FinalVersion}) – Чемпион: {champion}, экспортов в аналитику: {_root.AnalyticsExporter.ExportedSnapshots.Count}."));
                payload = new
                {
                    ok = true,
                    champion,
                    message = string.Create(
                        CultureInfo.InvariantCulture,
                        $"Flow 5.4: сезон '{closeResult.Value.SeasonId.Value}' закрыт! Зафиксирован неизменяемый Memento (Чемпион: {champion})."),
                    state = BuildTournamentStatePayloadUnderLock(hasCompleted, published, arenaSummary),
                };
            }
        }
        finally
        {
            _ = _tournamentGate.Release();
        }

        string json = JsonSerializer.Serialize(payload, WebJsonOptions);
        await WriteTextResponseAsync(context.Response, 200, "application/json; charset=utf-8", json)
            .ConfigureAwait(false);
    }

    private async Task HandleTournamentResetAsync(HttpListenerContext context, CancellationToken cancellationToken)
    {
        bool hasCompleted;
        string? arenaSummary;
        string? broadcastJson = null;
        await _sessionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _arenaMatchPublished = false;
            hasCompleted = _lastCompletedArenaEvent is not null;
            arenaSummary = FormatArenaCompletedSummary(_lastCompletedArenaEvent);
            if (_latestRadar is not null)
            {
                broadcastJson = JsonSerializer.Serialize(BuildStatePayload(_latestRadar, []), WebJsonOptions);
            }
        }
        finally
        {
            _ = _sessionGate.Release();
        }

        if (broadcastJson is not null)
        {
            BroadcastSseJson(broadcastJson);
        }

        object payload;
        await _tournamentGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ResetTournamentStateUnderLock();
            AppendTournamentLog(string.Create(
                CultureInfo.InvariantCulture,
                $"Открыт новый чистый турнирный сезон '{_root.SeasonId.Value}'."));
            payload = new
            {
                ok = true,
                message = string.Create(
                    CultureInfo.InvariantCulture,
                    $"Открыт новый сезон '{_root.SeasonId.Value}'."),
                state = BuildTournamentStatePayloadUnderLock(hasCompleted, false, arenaSummary),
            };
        }
        finally
        {
            _ = _tournamentGate.Release();
        }

        string json = JsonSerializer.Serialize(payload, WebJsonOptions);
        await WriteTextResponseAsync(context.Response, 200, "application/json; charset=utf-8", json)
            .ConfigureAwait(false);
    }

    private async Task HandleControlAsync(HttpListenerContext context, CancellationToken cancellationToken)
    {
        string op = context.Request.QueryString["op"] ?? string.Empty;
        (string? broadcastJson, BattleSessionCompletedEvent? completedEvent) = (null, null);
        bool pausedSnapshot;

        await _sessionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (string.Equals(op, "pause", StringComparison.OrdinalIgnoreCase))
            {
                _realTimeRunning = !_realTimeRunning;
                Volatile.Write(ref _waitingFirstInput, false);
                _lastBanner = _realTimeRunning
                    ? "Реалтайм 60 FPS возобновлён!"
                    : "Пауза (нажми [P/З] для продолжения или [N/Т] для одного шага)";

                if (_latestRadar is not null)
                {
                    broadcastJson = JsonSerializer.Serialize(BuildStatePayload(_latestRadar, []), WebJsonOptions);
                }
            }
            else if (string.Equals(op, "step", StringComparison.OrdinalIgnoreCase))
            {
                _realTimeRunning = false;
                Volatile.Write(ref _waitingFirstInput, false);
                (broadcastJson, completedEvent) = await StepSingleTickUnderLockAsync(cancellationToken).ConfigureAwait(false);
            }

            pausedSnapshot = !_realTimeRunning;
        }
        finally
        {
            _ = _sessionGate.Release();
        }

        await FinalizeStepBroadcastAndAutoPublishAsync(broadcastJson, completedEvent, cancellationToken).ConfigureAwait(false);

        string json = JsonSerializer.Serialize(new { paused = pausedSnapshot, autoTick = !pausedSnapshot }, WebJsonOptions);
        await WriteTextResponseAsync(context.Response, 200, "application/json; charset=utf-8", json)
            .ConfigureAwait(false);
    }

    private async Task HandleRestartAsync(HttpListenerContext context, CancellationToken cancellationToken)
    {
        string? mode = context.Request.QueryString["mode"];
        string? rules = context.Request.QueryString["rules"];
        string? shipClass = context.Request.QueryString["shipClass"];
        string? ai = context.Request.QueryString["ai"];
        string? format = context.Request.QueryString["format"];
        string? fog = context.Request.QueryString["fog"];
        string? damage = context.Request.QueryString["damage"];
        string? rotateFuel = context.Request.QueryString["rotateFuel"];
        string? fuelPlugin = context.Request.QueryString["fuel"];
        string? ammoPlugin = context.Request.QueryString["ammo"];
        string? meteoritesPlugin = context.Request.QueryString["meteorites"];
        string? refuelerPlugin = context.Request.QueryString["refueler"];
        bool humanAfter;
        bool rulesAfter;
        int seedAfter;
        string shipClassAfter;
        string aiAfter;
        bool twoVsTwoAfter;
        bool fogAfter;
        bool piercingAfter;
        bool rotateFuelAfter;
        RulePluginSelection pluginsAfter;
        string initialJson;

        await _sessionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (string.Equals(mode, "human", StringComparison.OrdinalIgnoreCase))
            {
                Volatile.Write(ref _humanControlled, true);
                _realTimeRunning = true;
            }
            else if (string.Equals(mode, "bots", StringComparison.OrdinalIgnoreCase))
            {
                Volatile.Write(ref _humanControlled, false);
                _realTimeRunning = true;
            }

            if (string.Equals(rules, "on", StringComparison.OrdinalIgnoreCase))
            {
                _withRulePlugins = true;
                if (!_pluginSelection.AnyEnabled)
                {
                    _pluginSelection = RulePluginSelection.All;
                }
            }
            else if (string.Equals(rules, "off", StringComparison.OrdinalIgnoreCase))
            {
                _withRulePlugins = false;
            }

            if (!string.IsNullOrWhiteSpace(shipClass) && ShipClassAliases.TryGetValue(shipClass, out string? normalizedClass))
            {
                _playerShipClass = normalizedClass;
            }

            if (!string.IsNullOrWhiteSpace(ai) && EnemyAiAliases.TryGetValue(ai, out string? normalizedAi))
            {
                _enemyAiType = normalizedAi;
            }

            if (string.Equals(format, "2v2", StringComparison.OrdinalIgnoreCase))
            {
                _twoVsTwo = true;
            }
            else if (string.Equals(format, "1v1", StringComparison.OrdinalIgnoreCase))
            {
                _twoVsTwo = false;
            }

            if (TryParseToggle(fog, out bool fogToggle))
            {
                _fogOfWar = fogToggle;
            }

            if (string.Equals(damage, "piercing", StringComparison.OrdinalIgnoreCase))
            {
                _armorPiercing = true;
            }
            else if (string.Equals(damage, "standard", StringComparison.OrdinalIgnoreCase))
            {
                _armorPiercing = false;
            }

            if (TryParseToggle(rotateFuel, out bool rotateFuelToggle))
            {
                _rotateCostsFuel = rotateFuelToggle;
            }

            bool pluginFlagSpecified = false;
            RulePluginSelection nextSelection = _pluginSelection;
            if (TryParseToggle(fuelPlugin, out bool enableFuel))
            {
                nextSelection = nextSelection with { EnableFuel = enableFuel };
                pluginFlagSpecified = true;
            }

            if (TryParseToggle(ammoPlugin, out bool enableAmmo))
            {
                nextSelection = nextSelection with { EnableAmmo = enableAmmo };
                pluginFlagSpecified = true;
            }

            if (TryParseToggle(meteoritesPlugin, out bool enableMeteorites))
            {
                nextSelection = nextSelection with { EnableMeteorites = enableMeteorites };
                pluginFlagSpecified = true;
            }

            if (TryParseToggle(refuelerPlugin, out bool enableRefueler))
            {
                nextSelection = nextSelection with { EnableRefueler = enableRefueler };
                pluginFlagSpecified = true;
            }

            if (pluginFlagSpecified)
            {
                _pluginSelection = nextSelection;
                _withRulePlugins = nextSelection.AnyEnabled;
            }

            _seed++;
            humanAfter = _humanControlled;
            rulesAfter = _withRulePlugins && _pluginSelection.AnyEnabled;
            seedAfter = _seed;
            shipClassAfter = _playerShipClass;
            aiAfter = _enemyAiType;
            twoVsTwoAfter = _twoVsTwo;
            fogAfter = _fogOfWar;
            piercingAfter = _armorPiercing;
            rotateFuelAfter = _rotateCostsFuel;
            pluginsAfter = _pluginSelection;
            initialJson = await InitializeBattleUnderLockAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _ = _sessionGate.Release();
        }

        BroadcastSseJson(initialJson);

        string json = JsonSerializer.Serialize(
            new
            {
                restarted = true,
                seed = seedAfter,
                human = humanAfter,
                rules = rulesAfter,
                shipClass = shipClassAfter,
                ai = aiAfter,
                twoVsTwo = twoVsTwoAfter,
                fogOfWar = fogAfter,
                armorPiercing = piercingAfter,
                rotateCostsFuel = rotateFuelAfter,
                plugins = new
                {
                    fuel = pluginsAfter.EnableFuel,
                    ammo = pluginsAfter.EnableAmmo,
                    meteorites = pluginsAfter.EnableMeteorites,
                    refueler = pluginsAfter.EnableRefueler,
                },
            },
            WebJsonOptions);
        await WriteTextResponseAsync(context.Response, 200, "application/json; charset=utf-8", json)
            .ConfigureAwait(false);
    }

    private async Task<string> CaptureSerializedStateAsync(CancellationToken cancellationToken)
    {
        await _sessionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_proxy is null || _latestRadar is null)
            {
                return "{}";
            }

            SectorRadarSnapshot radar = await _proxy.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
            _latestRadar = radar;
            return JsonSerializer.Serialize(BuildStatePayload(radar, _latestTickEvents), WebJsonOptions);
        }
        finally
        {
            _ = _sessionGate.Release();
        }
    }

    private void BroadcastSseJson(string json)
    {
        foreach (KeyValuePair<long, Channel<string>> entry in _sseChannels)
        {
            _ = entry.Value.Writer.TryWrite(json);
        }

        foreach (KeyValuePair<long, Channel<string>> entry in _wsChannels)
        {
            _ = entry.Value.Writer.TryWrite(json);
        }
    }

    private void CompleteAllSseChannels()
    {
        foreach (long key in _sseChannels.Keys)
        {
            if (_sseChannels.TryRemove(key, out Channel<string>? channel))
            {
                _ = channel.Writer.TryComplete();
            }
        }

        foreach (long key in _wsChannels.Keys)
        {
            if (_wsChannels.TryRemove(key, out Channel<string>? channel))
            {
                _ = channel.Writer.TryComplete();
            }
        }
    }

    private object BuildStatePayload(SectorRadarSnapshot radar, IReadOnlyList<IDomainEvent> tickEvents)
    {
        // Strictly Thread-Confined read: only consumes the immutable Volatile.Read snapshot published by BattleWorker.
        RuleTelemetrySnapshot? ruleSnap = _setup?.RuleBundle?.CaptureLatestSnapshot();
        double dockingRadius = _setup?.RuleBundle?.RefuelerDockingRadius ?? 10.0;
        bool applyFogFilter = _fogOfWar
            && _humanControlled
            && radar.Status == BattleSessionStatus.Running
            && radar.Fleets.Count > 0;
        HashSet<ShipId>? visibleEnemyShips = null;
        HashSet<MissileId>? visibleMissiles = null;
        if (applyFogFilter)
        {
            FleetVisibilitySnapshot vis = radar.Fleets[0].Visibility;
            visibleEnemyShips = new HashSet<ShipId>(vis.VisibleEnemyShips.Count);
            for (int i = 0; i < vis.VisibleEnemyShips.Count; i++)
            {
                _ = visibleEnemyShips.Add(vis.VisibleEnemyShips[i].Id);
            }

            visibleMissiles = new HashSet<MissileId>(vis.VisibleMissiles.Count);
            for (int i = 0; i < vis.VisibleMissiles.Count; i++)
            {
                _ = visibleMissiles.Add(vis.VisibleMissiles[i].Id);
            }
        }

        Dictionary<ShipId, (ShipTelemetry Telemetry, int FleetIndex)> shipPositions = [];
        List<object> shipsPayload = [];

        for (int f = 0; f < radar.Fleets.Count; f++)
        {
            FleetTelemetrySnapshot fleet = radar.Fleets[f];
            for (int s = 0; s < fleet.Ships.Count; s++)
            {
                ShipTelemetry ship = fleet.Ships[s];
                shipPositions[ship.Id] = (ship, f);

                if (applyFogFilter && f > 0 && visibleEnemyShips is not null && !visibleEnemyShips.Contains(ship.Id))
                {
                    continue;
                }

                int fuel = 0;
                int fuelCap = 0;
                int ammo = 0;
                int ammoCap = 0;
                if (ruleSnap is not null && ruleSnap.ResourcesByShip.TryGetValue(ship.Id, out ShipResourceSnapshot res))
                {
                    fuel = res.Fuel;
                    fuelCap = res.FuelCapacity;
                    ammo = res.Ammo;
                    ammoCap = res.AmmoCapacity;
                }

                shipsPayload.Add(new
                {
                    id = ship.Id.Value.ToString("N"),
                    fleetIndex = f,
                    player = _root.ResolvePlayerCallsign(fleet.PlayerId),
                    shipClass = ship.ShipClassId.Value,
                    x = ship.Position.X,
                    y = ship.Position.Y,
                    angleRad = ship.Heading.Radians,
                    shield = ship.Shield.Current,
                    maxShield = ship.Shield.Maximum,
                    hull = ship.Hull.Current,
                    maxHull = ship.Hull.Maximum,
                    fuel,
                    fuelCap,
                    ammo,
                    ammoCap,
                    active = ship.Status == ShipStatus.Alive,
                });
            }
        }

        List<object> missilesPayload = [];
        for (int i = 0; i < radar.ActiveMissiles.Count; i++)
        {
            MissileTelemetry missile = radar.ActiveMissiles[i];
            if (!missile.IsActive)
            {
                continue;
            }

            int fleetIdx = radar.Fleets.Count > 0 && missile.OwnerFleetId == radar.Fleets[0].FleetId ? 0 : 1;
            if (applyFogFilter && fleetIdx > 0 && visibleMissiles is not null && !visibleMissiles.Contains(missile.Id))
            {
                continue;
            }

            missilesPayload.Add(new
            {
                id = missile.Id.Value.ToString("N"),
                fleetIndex = fleetIdx,
                weaponType = missile.WeaponTypeId.Value,
                x = missile.Position.X,
                y = missile.Position.Y,
                vx = missile.Velocity.X,
                vy = missile.Velocity.Y,
            });
        }

        List<object> meteoritesPayload = [];
        if (ruleSnap is not null)
        {
            for (int i = 0; i < ruleSnap.Hazards.ActiveMeteorites.Count; i++)
            {
                MeteoriteTelemetry meteor = ruleSnap.Hazards.ActiveMeteorites[i];
                meteoritesPayload.Add(new
                {
                    id = meteor.MeteoriteId.Value.ToString("N"),
                    x = meteor.Position.X,
                    y = meteor.Position.Y,
                    vx = meteor.Velocity.X,
                    vy = meteor.Velocity.Y,
                    radius = meteor.Radius,
                    force = meteor.ImpactForce,
                });
            }
        }

        List<object> refuelersPayload = [];
        List<object> refuelLinksPayload = [];
        if (ruleSnap is not null)
        {
            for (int i = 0; i < ruleSnap.Refuelers.Refuelers.Count; i++)
            {
                RefuelerTelemetry unit = ruleSnap.Refuelers.Refuelers[i];
                int fleetIdx = radar.Fleets.Count > 0 && unit.FleetId == radar.Fleets[0].FleetId ? 0 : 1;
                if (applyFogFilter && fleetIdx > 0 && !IsWithinFriendlySensors(unit.Position, radar.Fleets[0].Ships, SpaceBattleCompositionRoot.RealTimeFogVisionRadius))
                {
                    continue;
                }

                refuelersPayload.Add(new
                {
                    id = unit.RefuelerId.Value.ToString("N"),
                    fleetIndex = fleetIdx,
                    x = unit.Position.X,
                    y = unit.Position.Y,
                    reserve = unit.FuelReserve,
                    capacity = unit.FuelCapacity,
                    dockingRadius,
                    state = unit.State.ToString(),
                    transfers = unit.CompletedTransfersCount,
                });

                if ((unit.State == RefuelerStateKind.Transferring || unit.State == RefuelerStateKind.Docking)
                    && unit.CurrentTargetShipId is { } targetId
                    && shipPositions.TryGetValue(targetId, out (ShipTelemetry Telemetry, int FleetIndex) targetEntry))
                {
                    refuelLinksPayload.Add(new
                    {
                        refuelerId = unit.RefuelerId.Value.ToString("N"),
                        shipId = targetId.Value.ToString("N"),
                        fleetIndex = fleetIdx,
                        fromX = unit.Position.X,
                        fromY = unit.Position.Y,
                        toX = targetEntry.Telemetry.Position.X,
                        toY = targetEntry.Telemetry.Position.Y,
                    });
                }
            }
        }

        List<object> impactsPayload = [];
        for (int i = 0; i < tickEvents.Count; i++)
        {
            if (tickEvents[i] is ShipDamagedEvent damaged
                && shipPositions.TryGetValue(damaged.ShipId, out (ShipTelemetry Telemetry, int FleetIndex) hitEntry))
            {
                ShipTelemetry hitShip = hitEntry.Telemetry;
                impactsPayload.Add(new
                {
                    shipId = damaged.ShipId.Value.ToString("N"),
                    fleetIndex = hitEntry.FleetIndex,
                    x = hitShip.Position.X,
                    y = hitShip.Position.Y,
                    damage = damaged.ShieldDamage + damaged.HullDamage,
                    shieldDamage = damaged.ShieldDamage,
                    hullDamage = damaged.HullDamage,
                    fatal = hitShip.Status != ShipStatus.Alive,
                });
            }
        }

        List<string> activePlugins = BuildActivePluginsList(ruleSnap);
        List<string> recentLogs = BuildRecentRuleLogsList(ruleSnap);

        int cooldownRemaining = 0;
        int cooldownMax = _humanPilot?.WeaponCooldownInterval ?? 5;
        if (_humanPilot is not null)
        {
            cooldownRemaining = Math.Max(0, _humanPilot.NextWeaponReadyTick - (radar.TickNumber + 1));
        }

        EndpointMetricsSnapshot? epMetrics = _endpointGateway?.CaptureMetrics();

        return new
        {
            sessionId = radar.SessionId.Value.ToString("N"),
            seed = _seed,
            serverInstance = _serverInstance,
            tick = radar.TickNumber,
            maxTicks = MaxTicksPerMatch,
            tickMs = ServerTickIntervalMs,
            status = radar.Status.ToString(),
            outcome = radar.Outcome.Status.ToString(),
            winner = radar.Outcome.WinnerPlayerId is { } winnerId ? _root.ResolvePlayerCallsign(winnerId) : null,
            winnerFleetIndex = radar.Outcome.WinnerFleetId is { } winFleetId && radar.Fleets.Count > 0
                ? (winFleetId == radar.Fleets[0].FleetId ? 0 : 1)
                : -1,
            bounds = new
            {
                minX = radar.SectorBounds.MinX,
                minY = radar.SectorBounds.MinY,
                width = radar.SectorBounds.Width,
                height = radar.SectorBounds.Height,
            },
            workerId = _proxy?.CurrentWorkerId ?? _activeWorkerId,
            threadId = _proxy?.LastExecutedThreadId ?? 0,
            generation = _proxy?.MigrationGeneration ?? 0,
            workers = _server?.WorkerIds ?? Array.Empty<string>(),
            endpointMetrics = new
            {
                accepted = epMetrics?.AcceptedUserMessages ?? 0,
                rateLimited = epMetrics?.RejectedRateLimited ?? 0,
                rejected = (epMetrics?.RejectedUnrouted ?? 0) + (epMetrics?.RejectedShuttingDown ?? 0),
                activeRoutes = _root.SessionRouter.RouteCount,
            },
            paused = !_realTimeRunning,
            waitingStart = _waitingFirstInput,
            humanMode = _humanControlled,
            rulesEnabled = _withRulePlugins && _pluginSelection.AnyEnabled,
            playerShipClass = _playerShipClass,
            enemyAi = _enemyAiType,
            twoVsTwo = _twoVsTwo,
            fogOfWar = _fogOfWar,
            visionRadius = _fogOfWar ? SpaceBattleCompositionRoot.RealTimeFogVisionRadius : 0.0,
            armorPiercing = _armorPiercing,
            rotateCostsFuel = _rotateCostsFuel,
            activeWeapon = _activeWeaponId.Value,
            plugins = new
            {
                fuel = _pluginSelection.EnableFuel,
                ammo = _pluginSelection.EnableAmmo,
                meteorites = _pluginSelection.EnableMeteorites,
                refueler = _pluginSelection.EnableRefueler,
            },
            hasCompletedArenaEvent = _lastCompletedArenaEvent is not null,
            arenaMatchPublished = _arenaMatchPublished,
            cooldownRemaining,
            cooldownMax,
            banner = _lastBanner,
            ships = shipsPayload,
            missiles = missilesPayload,
            meteorites = meteoritesPayload,
            refuelers = refuelersPayload,
            refuelLinks = refuelLinksPayload,
            impacts = impactsPayload,
            activePlugins,
            ruleLogs = recentLogs,
        };
    }

    private static WorkerOptions CreateArenaWorkerOptions()
    {
        return WorkerOptions.Create(
            inputQueueCapacity: 256,
            maxInputBatchSize: 16,
            maxMessagesPerGameQuantum: 8,
            maxForwardingHops: 8,
            idleWaitTimeout: TimeSpan.FromMilliseconds(1),
            orphanIdleTimeout: TimeSpan.FromMinutes(10)).Value;
    }

    private static void RegisterDefaultCallsigns(SpaceBattleCompositionRoot root)
    {
        _ = root.CreateNamedPlayerId("ТЫ");
        _ = root.CreateNamedPlayerId("Ас-ИИ");
        _ = root.CreateNamedPlayerId("Альфа-ИИ");
        _ = root.CreateNamedPlayerId("Омега-ИИ");
        _ = root.CreateNamedPlayerId("ace-vega");
        _ = root.CreateNamedPlayerId("cmdr-orion");
        _ = root.CreateNamedPlayerId("pilot-lyra");
        _ = root.CreateNamedPlayerId("admiral-cygnus");
    }

    private void ResetTournamentStateUnderLock()
    {
        _tournamentSeasonNumber++;
        _ = _root.ResetTournamentSeason();
        _closedSeasonStandings = null;
        _lastTournamentEvent = null;
        _tournamentDuplicatesSkipped = 0;
        _tournamentLogs.Clear();
    }

    private void AppendTournamentLog(string entry)
    {
        _tournamentLogs.Add(entry);
        if (_tournamentLogs.Count > 30)
        {
            _tournamentLogs.RemoveAt(0);
        }
    }

    private async Task<(bool HasCompleted, bool Published, string? Summary)> CaptureArenaCompletionSummaryAsync(
        CancellationToken cancellationToken)
    {
        await _sessionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return (
                _lastCompletedArenaEvent is not null,
                _arenaMatchPublished,
                FormatArenaCompletedSummary(_lastCompletedArenaEvent));
        }
        finally
        {
            _ = _sessionGate.Release();
        }
    }

    private string? FormatArenaCompletedSummary(BattleSessionCompletedEvent? completedEvent)
    {
        if (completedEvent is null)
        {
            return null;
        }

        string p1 = _root.ResolvePlayerCallsign(completedEvent.FirstPlayerId);
        string p2 = _root.ResolvePlayerCallsign(completedEvent.SecondPlayerId);
        string outcome = completedEvent.WinnerId is { } winId
            ? string.Create(CultureInfo.InvariantCulture, $"победа {_root.ResolvePlayerCallsign(winId)}")
            : "ничья";
        return string.Create(CultureInfo.InvariantCulture, $"{p1} vs {p2} ({outcome}, {completedEvent.TotalTicks} тиков)");
    }

    private object BuildTournamentStatePayloadUnderLock(bool hasCompletedArenaMatch, bool arenaMatchPublished, string? arenaSummary)
    {
        LeaderboardSnapshot snapshot = _root.Leaderboard.GetTop100Snapshot();
        List<object> entries = new(snapshot.Entries.Length);
        for (int i = 0; i < snapshot.Entries.Length; i++)
        {
            LeaderboardEntry entry = snapshot.Entries[i];
            PlayerProfileStatus? atomicStatus = _root.ProfileRepository.ExecuteAtomic(
                entry.PlayerId,
                repo => repo.FindById(entry.PlayerId)?.Status);
            string profileStatus = atomicStatus?.ToString() ?? (entry.IsDeactivated ? "Deactivated" : "Active");
            entries.Add(new
            {
                rank = entry.Rank,
                playerId = entry.PlayerId.Value.ToString("D"),
                callsign = _root.ResolvePlayerCallsign(entry.PlayerId),
                rating = entry.Rating.Value,
                isDeactivated = entry.IsDeactivated,
                profileStatus,
                inActiveBattle = _root.ActiveBattleChecker.HasActiveBattle(entry.PlayerId),
            });
        }

        object? finalStandingsPayload = null;
        if (_closedSeasonStandings is not null)
        {
            List<object> standingsRows = new(_closedSeasonStandings.Standings.Length);
            for (int i = 0; i < _closedSeasonStandings.Standings.Length; i++)
            {
                LeaderboardEntry entry = _closedSeasonStandings.Standings[i];
                standingsRows.Add(new
                {
                    rank = entry.Rank,
                    callsign = _root.ResolvePlayerCallsign(entry.PlayerId),
                    rating = entry.Rating.Value,
                    isDeactivated = entry.IsDeactivated,
                });
            }

            finalStandingsPayload = new
            {
                seasonId = _closedSeasonStandings.SeasonId.Value,
                finalVersion = _closedSeasonStandings.FinalVersion,
                closedAtUtc = _closedSeasonStandings.ClosedAtUtc.ToString("O", CultureInfo.InvariantCulture),
                totalPlayers = _closedSeasonStandings.TotalPlayers,
                deactivatedCount = _closedSeasonStandings.DeactivatedPlayersCount,
                entries = standingsRows,
            };
        }

        return new
        {
            seasonId = snapshot.SeasonId.Value,
            status = snapshot.Status.ToString(),
            version = snapshot.Version,
            totalPlayers = snapshot.TotalPlayers,
            processedReports = _root.TournamentConsumer.Reports.Count,
            duplicatesSkipped = _tournamentDuplicatesSkipped,
            wrongSeasonSkipped = _root.TournamentConsumer.SkippedWrongSeasonCount,
            completedPendingDeactivations = _root.TournamentConsumer.CompletedPendingDeactivationsCount,
            analyticsExports = _root.AnalyticsExporter.ExportedSnapshots.Count,
            hasLastEvent = _lastTournamentEvent is not null,
            hasCompletedArenaMatch,
            arenaMatchPublished,
            arenaSummary,
            leaderboard = entries,
            finalStandings = finalStandingsPayload,
            logs = _tournamentLogs.ToArray(),
        };
    }

    private string AllocateNextWorkerId(IReadOnlyList<string> existingWorkers)
    {
        HashSet<string> existing = new(existingWorkers, StringComparer.Ordinal);
        while (true)
        {
            _nextWorkerNumber++;
            string candidate = string.Create(CultureInfo.InvariantCulture, $"worker-{_nextWorkerNumber}");
            if (!existing.Contains(candidate))
            {
                return candidate;
            }
        }
    }

    private static object BuildOcpRunSummary(
        SpaceBattleCompositionRoot root,
        SectorRadarSnapshot radar,
        RuleTelemetrySnapshot? ruleSnap)
    {
        int fleet1Hull = 0;
        int fleet1Shield = 0;
        int fleet1Fuel = 0;
        int fleet1Ammo = 0;
        int fleet2Hull = 0;
        int fleet2Shield = 0;
        int fleet2Fuel = 0;
        int fleet2Ammo = 0;

        for (int f = 0; f < radar.Fleets.Count; f++)
        {
            FleetTelemetrySnapshot fleet = radar.Fleets[f];
            for (int s = 0; s < fleet.Ships.Count; s++)
            {
                ShipTelemetry ship = fleet.Ships[s];
                int fuel = 0;
                int ammo = 0;
                if (ruleSnap is not null && ruleSnap.ResourcesByShip.TryGetValue(ship.Id, out ShipResourceSnapshot res))
                {
                    fuel = res.Fuel;
                    ammo = res.Ammo;
                }

                if (f == 0)
                {
                    fleet1Hull += ship.Hull.Current;
                    fleet1Shield += ship.Shield.Current;
                    fleet1Fuel += fuel;
                    fleet1Ammo += ammo;
                }
                else
                {
                    fleet2Hull += ship.Hull.Current;
                    fleet2Shield += ship.Shield.Current;
                    fleet2Fuel += fuel;
                    fleet2Ammo += ammo;
                }
            }
        }

        return new
        {
            ticks = radar.TickNumber,
            outcome = radar.Outcome.Status.ToString(),
            winner = radar.Outcome.WinnerPlayerId is { } winId ? root.ResolvePlayerCallsign(winId) : null,
            fleet1Name = radar.Fleets.Count > 0 ? root.ResolvePlayerCallsign(radar.Fleets[0].PlayerId) : "-",
            fleet2Name = radar.Fleets.Count > 1 ? root.ResolvePlayerCallsign(radar.Fleets[1].PlayerId) : "-",
            fleet1Alive = radar.Fleets.Count > 0 ? radar.Fleets[0].AliveShipCount : 0,
            fleet2Alive = radar.Fleets.Count > 1 ? radar.Fleets[1].AliveShipCount : 0,
            fleet1Hull,
            fleet1Shield,
            fleet1Fuel,
            fleet1Ammo,
            fleet2Hull,
            fleet2Shield,
            fleet2Fuel,
            fleet2Ammo,
            ruleLogEntries = ruleSnap?.TotalRuleLogEntries ?? 0,
            activeMeteorites = ruleSnap?.Hazards.ActiveHazardCount ?? 0,
            totalRefuelTransfers = ruleSnap?.Refuelers.TotalCompletedTransfers ?? 0,
            totalFuelTransferred = ruleSnap?.Refuelers.TotalFuelTransferred ?? 0,
            activePlugins = BuildActivePluginsList(ruleSnap),
            recentLogs = BuildRecentRuleLogsList(ruleSnap),
        };
    }

    private static List<string> BuildActivePluginsList(RuleTelemetrySnapshot? ruleSnap)
    {
        List<string> activePlugins = [];
        if (ruleSnap is null)
        {
            return activePlugins;
        }

        for (int i = 0; i < ruleSnap.AttachedPlugins.Count; i++)
        {
            RulePluginDescriptor plugin = ruleSnap.AttachedPlugins[i];
            string hooks = PluginHookLabels.GetValueOrDefault(
                (plugin.HasActionInterceptor, plugin.HasTickPhaseHook),
                "passive");
            activePlugins.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"[P{plugin.Priority}] {plugin.Id.Value} ({hooks})"));
        }

        return activePlugins;
    }

    private static List<string> BuildRecentRuleLogsList(RuleTelemetrySnapshot? ruleSnap)
    {
        List<string> recentLogs = [];
        if (ruleSnap is null)
        {
            return recentLogs;
        }

        for (int i = 0; i < ruleSnap.RecentRuleLogs.Count; i++)
        {
            RuleExecutionLogEntry entry = ruleSnap.RecentRuleLogs[i];
            string detail = string.IsNullOrEmpty(entry.ErrorCode) ? string.Empty : $" ({entry.ErrorCode})";
            recentLogs.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"T{entry.TickNumber} [{entry.RuleId.Value}] {entry.Outcome}: {entry.Detail}{detail}"));
        }

        return recentLogs;
    }

    private static bool TryParseToggle(string? raw, out bool value)
    {
        if (string.Equals(raw, "on", StringComparison.OrdinalIgnoreCase)
            || string.Equals(raw, "1", StringComparison.Ordinal)
            || string.Equals(raw, "true", StringComparison.OrdinalIgnoreCase))
        {
            value = true;
            return true;
        }

        if (string.Equals(raw, "off", StringComparison.OrdinalIgnoreCase)
            || string.Equals(raw, "0", StringComparison.Ordinal)
            || string.Equals(raw, "false", StringComparison.OrdinalIgnoreCase))
        {
            value = false;
            return true;
        }

        value = false;
        return false;
    }

    private static bool IsWithinFriendlySensors(
        BattleCore.Primitives.Vector2D target,
        IReadOnlyList<ShipTelemetry> friendlyShips,
        double radius)
    {
        double radiusSq = radius * radius;
        for (int i = 0; i < friendlyShips.Count; i++)
        {
            ShipTelemetry ship = friendlyShips[i];
            if (ship.Status != ShipStatus.Alive)
            {
                continue;
            }

            double dx = target.X - ship.Position.X;
            double dy = target.Y - ship.Position.Y;
            if ((dx * dx) + (dy * dy) <= radiusSq)
            {
                return true;
            }
        }

        return false;
    }

    private static int ParseIntOrDefault(string? raw, int defaultValue, int minValue, int maxValue)
    {
        if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
        {
            return Math.Clamp(parsed, minValue, maxValue);
        }

        return defaultValue;
    }

    private static async Task WriteSseFrameAsync(
        HttpListenerResponse response,
        string frame,
        CancellationToken cancellationToken)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(frame);
        await response.OutputStream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
        await response.OutputStream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task WriteTextResponseAsync(
        HttpListenerResponse response,
        int statusCode,
        string contentType,
        string content)
    {
        try
        {
            byte[] buffer = Encoding.UTF8.GetBytes(content);
            response.StatusCode = statusCode;
            response.ContentType = contentType;
            response.ContentLength64 = buffer.Length;
            await response.OutputStream.WriteAsync(buffer).ConfigureAwait(false);
        }
        finally
        {
            SafeCloseResponse(response);
        }
    }

    private static void SafeCloseResponse(HttpListenerResponse response)
    {
        try
        {
            response.Close();
        }
        catch (HttpListenerException)
        {
            // Ignore already-closed client sockets.
        }
        catch (ObjectDisposedException)
        {
            // Ignore.
        }
    }

    private static void SafeAbortResponse(HttpListenerResponse response)
    {
        try
        {
            response.Abort();
        }
        catch (HttpListenerException)
        {
            // Ignore.
        }
        catch (ObjectDisposedException)
        {
            // Ignore.
        }
    }

    private static int FindAvailableLoopbackPort()
    {
        using TcpListener probe = new(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }

    private const string CanvasPageHtml = """
<!DOCTYPE html>
<html lang="ru">
<head>
<meta charset="utf-8" />
<meta name="viewport" content="width=device-width, initial-scale=1.0" />
<title>Space Battle – Real-Time 60 FPS Arena</title>
<style>
  :root {
    --bg: #02050b; --panel: rgba(8, 14, 28, 0.90); --border: #192b48; --text: #e2e8f0; --muted: #94a3b8;
    --cyan: #38bdf8; --teal: #2dd4bf; --rose: #fb7185; --amber: #fbbf24; --emerald: #34d399; --violet: #a78bfa;
  }
  * { box-sizing: border-box; font-family: 'Segoe UI', system-ui, -apple-system, sans-serif; user-select: none; }
  html, body { margin: 0; padding: 0; color: var(--text); background: var(--bg); }
  body {
    height: 100dvh; overflow: hidden; display: flex; flex-direction: column; padding: 6px 10px; gap: 6px;
    background:
      radial-gradient(ellipse at 16% 18%, rgba(56,189,248,0.10), transparent 46%),
      radial-gradient(ellipse at 86% 84%, rgba(244,63,94,0.09), transparent 44%),
      radial-gradient(ellipse at 50% 50%, rgba(99,102,241,0.05), transparent 65%),
      var(--bg);
  }
  .header {
    flex: 0 0 auto; display: flex; flex-wrap: wrap; justify-content: space-between; align-items: center;
    gap: 8px; min-height: 32px;
  }
  .brand { display: flex; align-items: center; gap: 10px; }
  .title {
    font-size: 16px; font-weight: 800; letter-spacing: 1.2px;
    background: linear-gradient(90deg, #38bdf8, #a78bfa, #fb7185); -webkit-background-clip: text; color: transparent;
  }
  .pill-live {
    font-size: 10px; font-weight: 700; padding: 2px 8px; border-radius: 999px;
    background: rgba(45,212,191,0.14); border: 1px solid rgba(45,212,191,0.40); color: #5eead4; letter-spacing: 0.7px;
  }
  .badges { display: flex; flex-wrap: wrap; gap: 6px; }
  .badge {
    background: var(--panel); border: 1px solid var(--border); border-radius: 999px;
    padding: 3px 10px; font-size: 12px; font-variant-numeric: tabular-nums;
    transition: border-color 0.25s, box-shadow 0.25s;
  }
  .badge.migrated { border-color: #a78bfa; box-shadow: 0 0 16px rgba(167,139,250,0.60); }
  .badge strong { color: var(--emerald); }

  .tab-bar { display: flex; flex-wrap: wrap; gap: 5px; align-items: center; }
  .tab-btn {
    background: rgba(13, 24, 44, 0.85); color: var(--muted); border: 1px solid #1f3559;
    border-radius: 999px; padding: 4px 12px; font-size: 12px; font-weight: 700; cursor: pointer;
    transition: all 0.16s ease;
  }
  .tab-btn:hover { color: var(--text); border-color: var(--cyan); background: rgba(25, 43, 73, 0.9); }
  .tab-btn.active {
    color: #f0f9ff; border-color: var(--cyan);
    background: linear-gradient(135deg, rgba(2,132,199,0.45), rgba(124,58,237,0.38));
    box-shadow: 0 0 14px rgba(56,189,248,0.28);
  }
  .tab-panel { display: none; flex: 1 1 0; min-height: 0; overflow: hidden; }
  .tab-panel.active { display: flex; flex-direction: column; }
  .tab-panel-scroll {
    flex: 1 1 0; min-height: 0; overflow-y: auto; display: flex; flex-direction: column; gap: 10px;
    padding-right: 2px; scrollbar-width: thin; scrollbar-color: #253b60 transparent;
  }
  .defense-card {
    background: var(--panel); border: 1px solid var(--border); border-radius: 12px;
    padding: 12px 14px; box-shadow: 0 12px 30px rgba(0,0,0,0.42);
  }
  .defense-bar { display: flex; flex-wrap: wrap; gap: 8px; align-items: center; justify-content: space-between; }
  .defense-actions { display: flex; flex-wrap: wrap; gap: 6px; align-items: center; }
  .grid-2 { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 10px; }
  .kpi-row { display: flex; flex-wrap: wrap; gap: 8px; margin-top: 8px; }
  .kpi {
    background: rgba(5, 10, 22, 0.92); border: 1px solid #1b3052; border-radius: 9px;
    padding: 6px 10px; font-size: 11.5px; font-variant-numeric: tabular-nums;
  }
  .kpi span { color: var(--muted); display: block; font-size: 10px; text-transform: uppercase; letter-spacing: 0.8px; }
  .kpi strong { color: var(--cyan); font-size: 14px; }
  .kpi strong.ok { color: var(--emerald); }
  .kpi strong.warn { color: var(--amber); }
  .kpi strong.bad { color: var(--rose); }
  .num-input {
    width: 82px; background: #071021; color: var(--text); border: 1px solid #2a436d; border-radius: 7px;
    padding: 4px 8px; font-size: 12px; font-family: Consolas, monospace; user-select: text;
  }
  .num-label { font-size: 11.5px; color: var(--muted); display: flex; align-items: center; gap: 5px; }
  .worker-chips { display: flex; flex-wrap: wrap; gap: 5px; margin-top: 5px; }
  .worker-chip {
    display: inline-flex; align-items: center; gap: 5px; padding: 3px 8px; border-radius: 999px;
    font-size: 11px; font-weight: 600; background: #0c172b; border: 1px solid #243b61; color: #cbd5e1;
    cursor: pointer; transition: all 0.14s ease;
  }
  .worker-chip:hover { border-color: var(--cyan); color: #fff; }
  .worker-chip.active {
    background: rgba(124, 58, 237, 0.28); border-color: var(--violet); color: #ede9fe;
    box-shadow: 0 0 12px rgba(167, 139, 250, 0.35);
  }
  .worker-chip .chip-x {
    font-size: 10px; color: #fda4af; padding: 0 3px; border-radius: 4px;
  }
  .worker-chip .chip-x:hover { background: rgba(244, 63, 94, 0.25); }
  .data-table { width: 100%; border-collapse: collapse; font-size: 12px; margin-top: 6px; font-variant-numeric: tabular-nums; }
  .data-table th, .data-table td { padding: 6px 8px; border-bottom: 1px solid #162642; text-align: left; }
  .data-table th { color: var(--muted); font-size: 10.5px; text-transform: uppercase; letter-spacing: 0.8px; }
  .data-table tr:hover td { background: rgba(56, 189, 248, 0.05); }
  .status-pill {
    display: inline-block; padding: 2px 7px; border-radius: 999px; font-size: 10.5px; font-weight: 700;
  }
  .status-pill.open { background: rgba(52,211,153,0.16); color: #6ee7b7; border: 1px solid rgba(52,211,153,0.35); }
  .status-pill.closed { background: rgba(251,113,133,0.16); color: #fda4af; border: 1px solid rgba(251,113,133,0.35); }
  .status-pill.frozen { background: rgba(56,189,248,0.16); color: #7dd3fc; border: 1px solid rgba(56,189,248,0.35); }
  .json-pre {
    font-family: Consolas, monospace; font-size: 11px; background: #030711; border: 1px solid #182740;
    border-radius: 8px; padding: 9px; max-height: 360px; overflow: auto; line-height: 1.42;
    color: #93c5fd; white-space: pre; user-select: text; margin: 6px 0 0;
  }
  button.gold { background: linear-gradient(135deg, #d97706, #b45309); border-color: #fbbf24; color: #fffbeb; }
  button.danger { background: linear-gradient(135deg, #9f1239, #881337); border-color: #fb7185; color: #fff1f2; }
  button:disabled { opacity: 0.45; cursor: not-allowed; }
  button.sm { padding: 3px 7px; font-size: 11px; border-radius: 6px; }

  .layout {
    flex: 1 1 0; min-height: 0; display: grid; grid-template-columns: minmax(0, 1fr) 288px;
    grid-template-rows: minmax(0, 1fr); gap: 8px;
  }
  .card {
    background: var(--panel); border: 1px solid var(--border); border-radius: 12px;
    box-shadow: 0 16px 38px rgba(0,0,0,0.52);
  }
  .arena-card {
    display: flex; flex-direction: column; min-height: 0; min-width: 0; padding: 7px; gap: 6px;
  }
  .canvas-stage {
    flex: 1 1 0; min-height: 0; min-width: 0; container-type: size; display: grid; place-items: center;
  }
  .canvas-wrap {
    position: relative;
    width: min(100cqw, calc(100cqh * 16 / 9));
    height: min(100cqh, calc(100cqw * 9 / 16));
    border-radius: 10px; overflow: hidden; border: 1px solid #1d3557; background: #02040a;
    transition: box-shadow 0.3s, border-color 0.3s;
  }
  .canvas-wrap.migrated { border-color: #a78bfa; box-shadow: 0 0 28px rgba(167,139,250,0.48); }
  .canvas-wrap canvas { width: 100%; height: 100%; display: block; }

  .banner {
    flex: 0 0 auto; padding: 5px 10px; border-radius: 8px;
    background: rgba(56, 189, 248, 0.08); border: 1px solid rgba(56, 189, 248, 0.22);
    font-size: 12px; color: #bae6fd; white-space: nowrap; overflow: hidden; text-overflow: ellipsis;
  }
  .toolbar { flex: 0 0 auto; display: flex; flex-wrap: wrap; align-items: center; gap: 4px; }
  .toolbar-sep { width: 1px; height: 18px; background: #1f3559; margin: 0 2px; }
  .side-details {
    flex: 0 0 auto;
    background: rgba(5, 10, 22, 0.88); border: 1px solid #1b3052; border-radius: 9px;
    margin-bottom: 7px; overflow: hidden;
  }
  .side-details summary {
    cursor: pointer; list-style: none; padding: 6px 9px; font-size: 10.5px; font-weight: 700;
    text-transform: uppercase; letter-spacing: 0.8px; color: #cbd5e1;
    display: flex; align-items: center; justify-content: space-between;
  }
  .side-details summary::-webkit-details-marker { display: none; }
  .side-details summary::after { content: '▸'; color: var(--cyan); font-size: 11px; transition: transform 0.14s; }
  .side-details[open] summary::after { transform: rotate(90deg); }
  .side-details[open] summary { border-bottom: 1px solid #162642; }
  .side-details-body { padding: 8px 9px; display: flex; flex-direction: column; gap: 7px; }
  .key-list {
    display: flex; flex-direction: column; gap: 4px; font-size: 11px; color: #cbd5e1;
    background: rgba(56, 189, 248, 0.05); border: 1px solid rgba(56, 189, 248, 0.16);
    border-radius: 8px; padding: 6px 8px;
  }
  .key-row { display: flex; align-items: center; justify-content: space-between; gap: 6px; line-height: 1.35; }
  .key-row span:last-child { color: var(--muted); text-align: right; font-size: 10.5px; }
  .flight-pad { display: grid; grid-template-columns: repeat(2, 1fr); gap: 4px; }
  .section-row {
    flex: 0 0 auto;
    display: flex; align-items: center; justify-content: flex-start; gap: 8px; margin: 6px 0 4px;
  }
  .section-row .section-title { margin: 0; min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  .section-mini-actions { display: flex; gap: 4px; flex-shrink: 0; }
  .section-mini-actions button { white-space: nowrap; }
  button {
    background: #101c31; color: var(--text); border: 1px solid #263d63; border-radius: 8px;
    padding: 5px 9px; cursor: pointer; font-size: 12px; font-weight: 600;
    transition: transform 0.08s, background 0.14s, border-color 0.14s;
  }
  button:hover { background: #192b49; border-color: var(--cyan); }
  button:active { transform: scale(0.96); }
  button.primary { background: linear-gradient(135deg, #0284c7, #0369a1); border-color: #38bdf8; }
  button.fire { background: linear-gradient(135deg, #e11d48, #be123c); border-color: #fb7185; }
  button.accent { background: linear-gradient(135deg, #7c3aed, #5b21b6); border-color: #a78bfa; }
  button.fs-btn { background: linear-gradient(135deg, #0f766e, #115e59); border-color: #2dd4bf; }
  button.rules-on { background: linear-gradient(135deg, #065f46, #047857); border-color: #34d399; color: #ecfdf5; }
  button.rules-off { background: #141a26; border-color: #475569; color: #94a3b8; }
  button.wpn-btn { padding: 4px 8px; font-size: 11px; }
  button.wpn-btn.active { background: linear-gradient(135deg, #0369a1, #4f46e5); border-color: #7dd3fc; color: #f0f9ff; box-shadow: 0 0 10px rgba(56,189,248,0.35); }
  .cfg-box {
    background: rgba(5, 10, 22, 0.90); border: 1px solid #1b3052; border-radius: 9px;
    padding: 7px 8px; font-size: 11px; display: flex; flex-direction: column; gap: 6px;
  }
  .cfg-row { display: grid; grid-template-columns: 1fr 1fr; gap: 5px; }
  .cfg-select {
    width: 100%; background: #071021; color: var(--text); border: 1px solid #2a436d;
    border-radius: 6px; padding: 3px 6px; font-size: 11px;
  }
  .cfg-checks { display: flex; flex-wrap: wrap; gap: 6px 8px; font-size: 10.5px; color: #cbd5e1; }
  .cfg-checks label { display: inline-flex; align-items: center; gap: 3px; cursor: pointer; }
  .cfg-checks input { accent-color: #38bdf8; margin: 0; }

  .side-card {
    display: flex; flex-direction: column; min-height: 0; overflow-x: hidden; overflow-y: auto; padding: 10px 12px;
    scrollbar-width: thin; scrollbar-color: #253b60 transparent;
  }
  .side-card > * { flex-shrink: 0; }
  .section-title {
    font-size: 10px; text-transform: uppercase; letter-spacing: 1.2px;
    color: var(--muted); margin: 10px 0 5px; font-weight: 700;
  }
  .ship-row {
    background: rgba(5, 10, 22, 0.90); border: 1px solid #192b48; border-radius: 9px;
    padding: 7px 9px; margin-bottom: 6px; font-size: 11px; font-variant-numeric: tabular-nums;
  }
  .ship-head { display: flex; justify-content: space-between; margin-bottom: 3px; font-weight: 700; }
  .bar-wrap { display: grid; grid-template-columns: 44px 1fr 48px; align-items: center; gap: 5px; margin-top: 3px; }
  .bar { height: 6px; background: #152138; border-radius: 3px; overflow: hidden; }
  .fill { height: 100%; transition: width 0.12s linear; border-radius: 3px; }
  .guide {
    background: rgba(56, 189, 248, 0.06); border: 1px solid rgba(56, 189, 248, 0.18);
    border-radius: 9px; padding: 8px 9px; font-size: 11px; line-height: 1.5; color: #cbd5e1;
  }
  .logs {
    font-family: Consolas, monospace; font-size: 10.5px; background: #030711; border: 1px solid #182740;
    border-radius: 8px; padding: 7px; max-height: 210px; overflow-y: auto; line-height: 1.4;
    color: #94a3b8; white-space: pre-wrap;
  }
  .logs.disabled {
    color: #64748b; border-color: #1e293b; background: #02050c; opacity: 0.78;
  }
  kbd {
    background: #17243a; border: 1px solid #3c5378; border-radius: 4px;
    padding: 0 5px; color: #f8fafc; font-size: 10.5px; font-family: Consolas, monospace;
  }

  /* Glassmorphic Fullscreen HUD overlay (hidden in normal mode, zero GPU backdrop-blur stalls) */
  .fs-hud { display: none; position: absolute; inset: 0; pointer-events: none; z-index: 10; }
  .fs-pill {
    background: rgba(5, 11, 23, 0.86);
    border: 1px solid rgba(148, 163, 184, 0.24); border-radius: 10px;
    box-shadow: 0 8px 24px rgba(0,0,0,0.52);
  }
  .fs-ships { position: absolute; top: 12px; left: 12px; width: 222px; display: flex; flex-direction: column; gap: 6px; }
  .fs-ship-card { padding: 6px 8px; font-size: 10.5px; font-variant-numeric: tabular-nums; }
  .fs-ship-card .ship-head { margin-bottom: 2px; font-size: 11px; }
  .fs-ship-card .bar-wrap { grid-template-columns: 34px 1fr 42px; gap: 4px; margin-top: 2px; }
  .fs-ship-card .bar { height: 4px; }
  .fs-top-right {
    position: absolute; top: 12px; right: 12px; display: flex; flex-direction: column;
    align-items: flex-end; gap: 6px; pointer-events: auto;
  }
  .fs-meta {
    padding: 5px 10px; font-size: 11.5px; font-variant-numeric: tabular-nums; color: #cbd5e1;
    transition: border-color 0.25s, box-shadow 0.25s;
  }
  .fs-meta strong { color: var(--emerald); }
  .fs-meta.migrated { border-color: #a78bfa; box-shadow: 0 0 18px rgba(167,139,250,0.65); }
  .fs-actions { display: flex; gap: 5px; padding: 4px; }
  .fs-actions button { padding: 4px 8px; font-size: 11px; border-radius: 7px; }
  .fs-hint {
    position: absolute; bottom: 10px; left: 50%; transform: translateX(-50%);
    padding: 5px 13px; font-size: 11.5px; color: #dbeafe; max-width: 82%;
    white-space: nowrap; overflow: hidden; text-overflow: ellipsis;
    opacity: 0.88; transition: opacity 0.45s ease;
  }
  .fs-hint.dimmed { opacity: 0.34; }

  body.is-fullscreen { padding: 0; gap: 0; background: #010308; }
  body.is-fullscreen .header,
  body.is-fullscreen .tab-panel:not(#panel-arena),
  body.is-fullscreen .side-card,
  body.is-fullscreen .banner,
  body.is-fullscreen .toolbar { display: none !important; }
  body.is-fullscreen #panel-arena { display: block !important; width: 100vw; height: 100dvh; }
  body.is-fullscreen .layout { display: block; width: 100vw; height: 100dvh; }
  body.is-fullscreen .arena-card {
    position: fixed; inset: 0; width: 100vw; height: 100dvh;
    padding: 0; border: 0; border-radius: 0; background: #010308; box-shadow: none;
  }
  body.is-fullscreen .canvas-wrap { border: 0; border-radius: 0; }
  body.is-fullscreen .fs-hud { display: block; }

  @media (max-width: 960px) {
    body:not(.is-fullscreen) { height: auto; overflow: auto; }
    body:not(.is-fullscreen) .layout { grid-template-columns: 1fr; grid-template-rows: auto; }
    body:not(.is-fullscreen) .grid-2 { grid-template-columns: 1fr; }
    body:not(.is-fullscreen) .canvas-stage { container-type: inline-size; aspect-ratio: 16 / 9; }
    body:not(.is-fullscreen) .canvas-wrap { width: 100%; height: 100%; }
  }
</style>
</head>
<body>
  <div class="header">
    <div class="brand">
      <div class="title">SPACE BATTLE – DEFENSE CONSOLE</div>
      <span class="pill-live">60 FPS · 20 HZ · 48-DIR</span>
    </div>
    <div class="tab-bar">
      <button tabindex="-1" class="tab-btn active" id="tab-btn-arena" onclick="switchTab('arena', this)">⚔️ Арена (3+4)</button>
      <button tabindex="-1" class="tab-btn" id="tab-btn-ocp" onclick="switchTab('ocp', this)">🧩 OCP-сравнение</button>
      <button tabindex="-1" class="tab-btn" id="tab-btn-tournament" onclick="switchTab('tournament', this)">🏆 Турнир (5)</button>
      <button tabindex="-1" class="tab-btn" id="tab-btn-snapshot" onclick="switchTab('snapshot', this)">💾 JSON и Воркеры</button>
    </div>
    <div class="badges">
      <div class="badge">FPS: <strong id="b-fps">60</strong></div>
      <div class="badge">Тик: <strong id="b-tick">0</strong></div>
      <div class="badge" id="badge-worker">S<strong id="b-srv">1</strong> · <strong id="b-worker">-</strong> (#<strong id="b-thread">0</strong> · G<strong id="b-gen">0</strong>)</div>
      <div class="badge">Статус: <strong id="b-status">Running</strong></div>
    </div>
  </div>

  <div class="tab-panel active" id="panel-arena">
    <div class="layout">
      <div class="card arena-card">
        <div class="canvas-stage">
          <div class="canvas-wrap" id="canvas-wrap">
            <canvas id="arena"></canvas>
            <div class="fs-hud">
              <div class="fs-ships" id="fs-ships-panel"></div>
              <div class="fs-top-right">
                <div class="fs-pill fs-meta" id="fs-badge-worker">
                  <strong id="fs-fps">60</strong> FPS · T <strong id="fs-tick">0</strong> · <strong id="fs-worker">-</strong> #<strong id="fs-thread">0</strong> · G<strong id="fs-gen">0</strong>
                </div>
                <div class="fs-pill fs-actions">
                  <button tabindex="-1" class="accent" onclick="migrateThread(this)" title="Перенести поток (M/Ь)">⇄ Поток</button>
                  <button tabindex="-1" onclick="controlOp('pause', this)" id="fs-btn-pause" title="Пауза (P/З)">⏸</button>
                  <button tabindex="-1" onclick="restartBattle({mode: currentHuman ? 'bots' : 'human'}, this)" id="fs-btn-mode">Ты/ИИ</button>
                  <button tabindex="-1" onclick="restartBattle({}, this)" title="Рестарт (R/К)">↻</button>
                  <button tabindex="-1" class="fs-btn" onclick="toggleFullscreen(this)" title="Выйти (V/М/Esc)">✕ Выйти</button>
                </div>
              </div>
              <div class="fs-pill fs-hint" id="fs-hint">W/Ц – газ · A/Ф, D/В – вираж · Space/А – торпеды · M/Ь – поток · V/М – выход</div>
            </div>
          </div>
        </div>
        <div class="banner" id="banner">Подключение к BattleExecutionServer...</div>
        <div class="toolbar">
          <button tabindex="-1" class="wpn-btn active" id="btn-wpn-plasma" onclick="selectWeapon('rapid-plasma', this)" title="Rapid Plasma: урон 24, скор. 4.0, КД 4">[1] Плазма</button>
          <button tabindex="-1" class="wpn-btn" id="btn-wpn-laser" onclick="selectWeapon('rt-laser', this)" title="Pulse Laser: урон 14, скор. 5.8, КД 2">[2] Лазер</button>
          <button tabindex="-1" class="wpn-btn" id="btn-wpn-torpedo" onclick="selectWeapon('rt-torpedo', this)" title="Heavy Torpedo: урон 48, скор. 2.8, КД 8">[3] Торпеда</button>
          <span class="toolbar-sep"></span>
          <button tabindex="-1" class="accent" onclick="migrateThread(this)">⇄ Поток (M)</button>
          <button tabindex="-1" onclick="controlOp('pause', this)" id="btn-pause">Пауза (P)</button>
          <button tabindex="-1" onclick="restartBattle({mode: currentHuman ? 'bots' : 'human'}, this)" id="btn-mode">Режим: Ты vs ИИ</button>
          <button tabindex="-1" class="rules-on" onclick="restartBattle({rules: currentRules ? 'off' : 'on'}, this)" id="btn-rules">RuleBus: ON</button>
          <button tabindex="-1" class="gold" id="btn-publish-arena" onclick="publishArenaFromToolbar(this)" disabled title="Опубликовать завершённый бой Арены в Турнир (Контекст 5)">🏆 В Турнир</button>
          <button tabindex="-1" onclick="restartBattle({}, this)">↻ Рестарт (R)</button>
          <button tabindex="-1" class="fs-btn" onclick="toggleFullscreen(this)" id="btn-fs">⛶ Полный экран (V)</button>
        </div>
      </div>

      <div class="card side-card">
        <details class="side-details">
          <summary>Управление (RU/EN) · W/A/D + Space</summary>
          <div class="side-details-body">
            <div class="key-list">
              <div class="key-row"><span><kbd>W</kbd>/<kbd>Ц</kbd>/<kbd>↑</kbd></span><span>Тяга вперёд</span></div>
              <div class="key-row"><span><kbd>A</kbd>/<kbd>Ф</kbd> · <kbd>D</kbd>/<kbd>В</kbd></span><span>Поворот (48 курсов)</span></div>
              <div class="key-row"><span><kbd>Space</kbd>/<kbd>А</kbd></span><span>Огонь</span></div>
              <div class="key-row"><span><kbd>1</kbd> <kbd>2</kbd> <kbd>3</kbd></span><span>Выбор оружия</span></div>
              <div class="key-row"><span><kbd>M</kbd>/<kbd>Ь</kbd></span><span>Перенос потока</span></div>
              <div class="key-row"><span><kbd>P</kbd>/<kbd>З</kbd></span><span>Пауза</span></div>
              <div class="key-row"><span><kbd>R</kbd>/<kbd>К</kbd></span><span>Рестарт боя</span></div>
              <div class="key-row"><span><kbd>V</kbd>/<kbd>М</kbd></span><span>Полный экран</span></div>
            </div>
            <div class="flight-pad">
              <button tabindex="-1" class="primary sm" id="btn-move" onpointerdown="event.preventDefault(); setHoldButton('thrust', true)" onpointerup="setHoldButton('thrust', false)" onpointerleave="setHoldButton('thrust', false)" onpointercancel="setHoldButton('thrust', false)">▲ Газ (W/Ц)</button>
              <button tabindex="-1" class="fire sm" id="btn-fire" onpointerdown="event.preventDefault(); setHoldButton('fire', true)" onpointerup="setHoldButton('fire', false)" onpointerleave="setHoldButton('fire', false)" onpointercancel="setHoldButton('fire', false)">★ ОГОНЬ (Space)</button>
              <button tabindex="-1" class="sm" id="btn-left" onpointerdown="event.preventDefault(); setHoldButton('left', true)" onpointerup="setHoldButton('left', false)" onpointerleave="setHoldButton('left', false)" onpointercancel="setHoldButton('left', false)">↺ Лево (A/Ф)</button>
              <button tabindex="-1" class="sm" id="btn-right" onpointerdown="event.preventDefault(); setHoldButton('right', true)" onpointerup="setHoldButton('right', false)" onpointerleave="setHoldButton('right', false)" onpointercancel="setHoldButton('right', false)">↻ Право (D/В)</button>
            </div>
          </div>
        </details>
        <details class="side-details">
          <summary>Тактическая настройка (3+4)</summary>
          <div class="side-details-body">
            <div class="cfg-row">
              <select id="cfg-ship-class" class="cfg-select" title="Класс твоего корабля (ShipClassCatalog)">
                <option value="starfighter">Starfighter</option>
                <option value="interceptor">Interceptor</option>
                <option value="cruiser">Cruiser</option>
              </select>
              <select id="cfg-enemy-ai" class="cfg-select" title="Стратегия ИИ противника (Strategy/LSP)">
                <option value="ace">ИИ: ArenaAce</option>
                <option value="hunter">ИИ: Hunter</option>
                <option value="kiter">ИИ: Kiter</option>
                <option value="sniper">ИИ: Sniper</option>
              </select>
            </div>
            <div class="cfg-row">
              <select id="cfg-format" class="cfg-select" title="Формат боя">
                <option value="1v1">1×1 Дуэль</option>
                <option value="2v2">2×2 с ведомым</option>
              </select>
              <button tabindex="-1" class="primary sm" onclick="applyTacticalConfig(this)">▶ Применить бой</button>
            </div>
            <div class="cfg-checks">
              <label title="Flow 3.12: серверный радар PeriodicSensorPolicy (радиус 64u)"><input type="checkbox" id="cfg-fog" /> Туман 3.12</label>
              <label title="Flow 3.9: ShieldFirstDamageModel (35% бронебойность)"><input type="checkbox" id="cfg-piercing" /> Пробитие 3.9</label>
              <label title="Flow 4.2: расход топлива на поворот"><input type="checkbox" id="cfg-rot-fuel" /> Поворот=Топл.</label>
            </div>
            <div class="cfg-checks" title="Flow 4.7: независимое подключение плагинов RuleBus">
              <label><input type="checkbox" id="cfg-p-fuel" checked /> Fuel</label>
              <label><input type="checkbox" id="cfg-p-ammo" checked /> Ammo</label>
              <label><input type="checkbox" id="cfg-p-meteor" checked /> Meteorites</label>
              <label><input type="checkbox" id="cfg-p-refuel" checked /> Refueler</label>
            </div>
          </div>
        </details>
        <div class="section-row">
          <div class="section-title" title="Клик по чипу воркера – перенос активного боя на этот поток">Воркеры</div>
          <div class="section-mini-actions">
            <button tabindex="-1" class="sm" onclick="scaleWorkers('add', null, this)" title="Добавить воркер в пул">+W</button>
            <button tabindex="-1" class="sm" onclick="scaleWorkers('remove', null, this)" title="Убрать воркер (с эвакуацией)">−W</button>
            <button tabindex="-1" class="sm" onclick="runLiveSnapshot(this, false)" title="JSON-снимок -> Рестарт сервера -> Продолжить">📸 JSON</button>
          </div>
        </div>
        <div class="worker-chips" id="arena-workers-bar"></div>
        <div class="section-title">Корабли и ресурсы</div>
        <div id="ships-panel"></div>
        <div class="section-title" id="logs-title">Журнал плагинов (RuleBus: ON)</div>
        <div class="logs" id="logs-panel">Загрузка плагинов...</div>
      </div>
    </div>
  </div>

  <div class="tab-panel" id="panel-ocp">
    <div class="tab-panel-scroll">
      <div class="defense-card">
        <div class="defense-bar">
          <div>
            <div style="font-size:15px;font-weight:800;color:#7dd3fc">Сценарий 2: Проверка OCP на одном Seed (Pure BattleCore vs Full RuleBus)</div>
            <div style="font-size:12px;color:var(--muted);margin-top:2px">Два одинаковых боя (HunterBot vs SniperBot) на идентичном Seed: слева чистый <code style="color:#cbd5e1">NoOpRuleExecutionPipeline</code>, справа 4 подключаемых плагина Контекста 4 (Топливо, Боекомплект, Метеориты, Заправщики) без единой правки ядра.</div>
          </div>
          <div class="defense-actions">
            <label class="num-label">Seed: <input class="num-input" type="number" id="ocp-seed" value="777" min="1" max="999999" /></label>
            <label class="num-label">Тиков: <input class="num-input" type="number" id="ocp-ticks" value="40" min="10" max="120" /></label>
            <button tabindex="-1" class="primary" id="btn-ocp-run" onclick="runOcpComparison(this)">▶ Запустить OCP-сравнение</button>
          </div>
        </div>
        <div class="banner" id="ocp-banner" style="margin-top:8px">Нажми «Запустить OCP-сравнение», чтобы прогнать оба боя бок о бок.</div>
      </div>

      <div class="grid-2">
        <div class="defense-card">
          <div class="section-title" style="margin-top:0;color:#94a3b8">Pure BattleCore (NoOpRuleExecutionPipeline · 0 плагинов)</div>
          <div class="kpi-row" id="ocp-pure-kpis"></div>
          <div class="section-title">Состояние флотов на финише</div>
          <div id="ocp-pure-fleets" class="guide">Нет данных – запусти сравнение.</div>
        </div>

        <div class="defense-card">
          <div class="section-title" style="margin-top:0;color:#34d399">Full RuleBus (Контекст 4 · Топливо + БК + Метеориты + Заправщики)</div>
          <div class="kpi-row" id="ocp-plug-kpis"></div>
          <div class="section-title">Состояние флотов, угроз и заправок</div>
          <div id="ocp-plug-fleets" class="guide">Нет данных – запусти сравнение.</div>
          <div class="section-title">Подключённые плагины (по приоритету) и журнал RuleBus</div>
          <div class="logs" id="ocp-plug-logs" style="max-height:220px">Нет данных.</div>
        </div>
      </div>
    </div>
  </div>

  <div class="tab-panel" id="panel-tournament">
    <div class="tab-panel-scroll">
      <div class="defense-card">
        <div class="defense-bar">
          <div>
            <div style="font-size:15px;font-weight:800;color:#fbbf24">Сценарий 3: Контекст 5 – Турнир, Elo, Идемпотентность, Flow 5.3 и Flow 5.4</div>
            <div style="font-size:12px;color:var(--muted);margin-top:2px">Интеграционная шина <code style="color:#cbd5e1">BattleCore -> EventBus -> Tournament</code>: канонические блокировки пар (<code style="color:#cbd5e1">HS-10</code>), lock-free Top-100 (<code style="color:#cbd5e1">HS-11</code>), идемпотентность по <code style="color:#cbd5e1">SessionId</code>, деактивация с заморозкой (5.3) и закрытие сезона Memento (5.4).</div>
          </div>
          <div class="defense-actions">
            <button tabindex="-1" class="primary" onclick="runTournamentAction('/api/tournament/mini', this)">▶ Мини-турнир (6 матчей)</button>
            <button tabindex="-1" class="gold" id="btn-tourn-publish-arena" onclick="runTournamentAction('/api/tournament/publish-arena', this)">🏆 Опубликовать бой Арены</button>
            <button tabindex="-1" class="accent" id="btn-tourn-dup" onclick="runTournamentAction('/api/tournament/duplicate', this)">🔁 Повторить дубль</button>
            <button tabindex="-1" class="fs-btn" onclick="runTournamentAction('/api/tournament/anti-win-trading', this)" title="7 матчей одной пары: короткий матч <10 тиков + спад x0.5 -> x0.25 -> x0.125 -> x0.0">⚡ Тест HS-10</button>
            <button tabindex="-1" class="danger" id="btn-tourn-close" onclick="runTournamentAction('/api/tournament/close-season', this)">🔒 Закрыть сезон (5.4)</button>
            <button tabindex="-1" onclick="runTournamentAction('/api/tournament/reset', this)">↻ Новый сезон</button>
          </div>
        </div>
        <div class="banner" id="tourn-banner" style="margin-top:8px">Загрузка состояния турнирного сезона...</div>
        <div class="kpi-row" id="tourn-kpis"></div>
      </div>

      <div class="grid-2">
        <div class="defense-card">
          <div class="section-title" style="margin-top:0">Top-100 Таблица лидеров (DeadlockFreeLeaderboardProxy · Volatile.Read)</div>
          <table class="data-table">
            <thead>
              <tr><th>#</th><th>Позывной</th><th>Elo</th><th>Статус</th><th>Действия</th></tr>
            </thead>
            <tbody id="tourn-table-body">
              <tr><td colspan="5" style="color:var(--muted)">Пока нет завершённых матчей. Запусти «Мини-турнир» или опубликуй бой Арены.</td></tr>
            </tbody>
          </table>
          <div id="tourn-history-wrap" style="display:none;margin-top:12px">
            <div class="section-title" style="color:#7dd3fc" id="tourn-history-title">История матчей (PlayerRatedMatchHistory)</div>
            <div class="guide" id="tourn-history-summary"></div>
            <table class="data-table">
              <thead><tr><th>Матч</th><th>Соперник</th><th>Исход</th><th>Elo</th><th>HS-10</th><th>Тики</th></tr></thead>
              <tbody id="tourn-history-body"></tbody>
            </table>
          </div>
          <div id="tourn-final-standings" style="display:none;margin-top:12px">
            <div class="section-title" style="color:#fbbf24">Неизменяемый Memento: SeasonFinalStandings (Flow 5.4)</div>
            <div class="guide" id="tourn-standings-body"></div>
          </div>
        </div>

        <div class="defense-card">
          <div class="section-title" style="margin-top:0">Связь с живой Ареной (Контекст 3 -> Контекст 5)</div>
          <div class="guide" id="tourn-arena-status">Заверши бой на вкладке «Арена» (или в режиме «Демо 2×2»), и его событие <code style="color:#7dd3fc">BattleSessionCompletedEvent</code> можно будет отправить в рейтинг одной кнопкой (повторное нажатие покажет <code style="color:#fbbf24">SkippedDuplicateSession</code>).</div>
          <div class="section-title">Журнал обработки событий EventBus</div>
          <div class="logs" id="tourn-logs" style="max-height:290px">Событий пока нет.</div>
        </div>
      </div>
    </div>
  </div>

  <div class="tab-panel" id="panel-snapshot">
    <div class="tab-panel-scroll">
      <div class="defense-card">
        <div class="defense-bar">
          <div>
            <div style="font-size:15px;font-weight:800;color:#a78bfa">Сценарий 4 + LEC05: Динамический пул воркеров, SoftStop-эвакуация и JSON-снимок/восстановление</div>
            <div style="font-size:12px;color:var(--muted);margin-top:2px">Управляй потоками <code style="color:#cbd5e1">BattleExecutionServer</code> на лету (удаление активного воркера эвакуирует живой бой через <code style="color:#cbd5e1">GameMigrationProxy</code>!), снимай реальный JSON-снимок сервера с выключением и побитово точным восстановлением.</div>
          </div>
          <div class="defense-actions">
            <button tabindex="-1" class="rules-on" onclick="scaleWorkers('add', null, this)">+ Добавить воркер</button>
            <button tabindex="-1" class="accent" onclick="migrateThread(this)">⇄ Перенести поток</button>
            <button tabindex="-1" class="danger" onclick="scaleWorkers('remove', null, this)">− Убрать последний воркер</button>
          </div>
        </div>
        <div class="kpi-row" id="snap-worker-kpis"></div>
        <div class="section-title">Активные потоки (клик – миграция на воркер, ✕ – SoftStop и эвакуация боя)</div>
        <div class="worker-chips" id="snap-workers-bar"></div>
      </div>

      <div class="grid-2">
        <div class="defense-card">
          <div class="defense-bar">
            <div class="section-title" style="margin:0;color:#38bdf8">Живой JSON-снимок Арены -> Рестарт сервера -> Продолжить</div>
            <button tabindex="-1" class="primary" id="btn-snap-live" onclick="runLiveSnapshot(this, true)">📸 Снять JSON и восстановить Арену</button>
          </div>
          <div class="banner" id="snap-live-banner" style="margin-top:8px">Нажми кнопку: текущий BattleExecutionServer выполнит Graceful Shutdown, сериализует состояние в JSON и поднимет новый экземпляр сервера с 100% Bit-Exact replay (работает даже для живого боя Ты vs ИИ!).</div>
          <div class="kpi-row" id="snap-live-kpis"></div>
          <div class="section-title">Реальный JSON снимка (ServerExecutionSnapshot · можно выделять и копировать)</div>
          <pre class="json-pre" id="snap-json-view">Снимок ещё не снимался.</pre>
        </div>

        <div class="defense-card">
          <div class="defense-bar">
            <div class="section-title" style="margin:0;color:#34d399">Эталонный тест (Сценарий 4 из консоли · Split Tick 10 -> 24)</div>
            <button tabindex="-1" class="fs-btn" id="btn-snap-demo" onclick="runReferenceSnapshotDemo(this)">✓ Запустить эталонный тест</button>
          </div>
          <div class="banner" id="snap-demo-banner" style="margin-top:8px">Прогоняет <code style="color:#fff">TournamentDemoFacade.RunJsonSnapshotAndRestoreDemoAsync(withRulePlugins: true)</code>: прерывает сервер на тике 10, сохраняет JSON, поднимает новый сервер и сверяет финал с непрерывным эталоном побитово.</div>
          <div class="kpi-row" id="snap-demo-kpis"></div>
          <div class="section-title">Лог эталонного прогона</div>
          <pre class="json-pre" id="snap-demo-log" style="max-height:260px">Эталонный тест ещё не запускался.</pre>
        </div>
      </div>

      <div class="grid-2">
        <div class="defense-card">
          <div class="defense-bar">
            <div class="section-title" style="margin:0;color:#fbbf24">PRAC03 + LEC05: Межпроцессная миграция (2 процесса ОС) и Бенчмарк Endpoint</div>
            <div class="defense-actions">
              <button tabindex="-1" class="gold sm" onclick="runTwoProcessMigration(this)">🚀 2-Process OS Migration</button>
              <button tabindex="-1" class="primary sm" onclick="runEndpointBenchmark(this)">⚡ Бенчмарк (1W vs 3W)</button>
            </div>
          </div>
          <div class="banner" id="prac3-banner" style="margin-top:8px">Запусти реальную миграцию игры между двумя отдельными процессами ОС (<code style="color:#fff">PID A != PID B</code>) или синтетический бенчмарк пропускной способности Endpoint (req/s + отбрасывание устаревших поколений шага <code style="color:#fff">N</code>).</div>
          <div class="kpi-row" id="prac3-kpis"></div>
        </div>

        <div class="defense-card">
          <div class="defense-bar">
            <div class="section-title" style="margin:0;color:#2dd4bf">PRAC01–06 + LEC06–07: 4-Уровневый IoC HotReload, Bridge O(1), 2PC, Adapter, MacroBuilder &amp; WS</div>
            <button tabindex="-1" class="accent sm" onclick="runCoursePatterns(this)">🔥 Запустить проверку</button>
          </div>
          <div class="banner" id="prac-patterns-banner" style="margin-top:8px">Двусторонний WebSocket доступен по <code style="color:#5eead4">/ws</code>. Нажми кнопку, чтобы выполнить живой <code style="color:#fff">HotSwapProxyRuleScope</code>, <code style="color:#fff">ScopedBattleCommand</code>, <code style="color:#fff">BridgeBattleCommand.Stop()</code>, откат 2PC (<code style="color:#fff">TransactionalStateStore</code>), runtime <code style="color:#fff">DynamicAdapterGenerator</code> и <code style="color:#fff">MacroBuilder</code>.</div>
          <div class="kpi-row" id="prac-patterns-kpis"></div>
        </div>
      </div>
    </div>
  </div>

<script>
const LOGICAL_W = 1280;
const LOGICAL_H = 720;
const canvas = document.getElementById('arena');
const ctx = canvas.getContext('2d', { alpha: false });

const dom = {
  bFps: document.getElementById('b-fps'),
  fsFps: document.getElementById('fs-fps'),
  bTick: document.getElementById('b-tick'),
  bSrv: document.getElementById('b-srv'),
  bWorker: document.getElementById('b-worker'),
  bThread: document.getElementById('b-thread'),
  bGen: document.getElementById('b-gen'),
  bStatus: document.getElementById('b-status'),
  fsTick: document.getElementById('fs-tick'),
  fsWorker: document.getElementById('fs-worker'),
  fsThread: document.getElementById('fs-thread'),
  fsGen: document.getElementById('fs-gen'),
  banner: document.getElementById('banner'),
  fsHint: document.getElementById('fs-hint'),
  btnPause: document.getElementById('btn-pause'),
  fsBtnPause: document.getElementById('fs-btn-pause'),
  btnMode: document.getElementById('btn-mode'),
  fsBtnMode: document.getElementById('fs-btn-mode'),
  btnRules: document.getElementById('btn-rules'),
  btnPublishArena: document.getElementById('btn-publish-arena'),
  btnFs: document.getElementById('btn-fs'),
  arenaWorkersBar: document.getElementById('arena-workers-bar'),
  snapWorkersBar: document.getElementById('snap-workers-bar'),
  snapWorkerKpis: document.getElementById('snap-worker-kpis'),
  shipsPanel: document.getElementById('ships-panel'),
  fsShipsPanel: document.getElementById('fs-ships-panel'),
  logsTitle: document.getElementById('logs-title'),
  logsPanel: document.getElementById('logs-panel'),
};

let activeTab = 'arena';
let ocpLoadedOnce = false;
let lastWorkersKey = '';
let lastSyncedConfigSessionId = '';

function syncCanvasResolution() {
  // Cap DPR at 1.5 (exact native 1920x1080 on 1080p fullscreen, avoids wasteful 2560x1440 fill-rate spikes)
  const dpr = Math.min(window.devicePixelRatio || 1, 1.5);
  const targetW = Math.max(1, Math.round(LOGICAL_W * dpr));
  const targetH = Math.max(1, Math.round(LOGICAL_H * dpr));
  if (canvas.width !== targetW || canvas.height !== targetH) {
    canvas.width = targetW;
    canvas.height = targetH;
  }
}
syncCanvasResolution();
window.addEventListener('resize', syncCanvasResolution);

// Self-healing opaque offscreen deep-space nebula cache (automatically rebuilds on GPU context restore)
const bgCache = document.createElement('canvas');
bgCache.width = LOGICAL_W;
bgCache.height = LOGICAL_H;
const bctx = bgCache.getContext('2d', { alpha: false });
let bgCacheDirty = true;
let nebulaGrad1 = null;
let nebulaGrad2 = null;
let sprites = null;
let fpsFrameCount = 0;
let fpsWindowStartMs = performance.now();
let lastFpsShown = -1;

function rebuildBackgroundCache() {
  if (!bctx || (bctx.isContextLost && bctx.isContextLost())) return;
  bctx.setTransform(1, 0, 0, 1, 0, 0);
  bctx.globalCompositeOperation = 'source-over';
  bctx.globalAlpha = 1;
  const baseGrad = bctx.createRadialGradient(LOGICAL_W * 0.5, LOGICAL_H * 0.5, 60, LOGICAL_W * 0.5, LOGICAL_H * 0.5, LOGICAL_W * 0.72);
  baseGrad.addColorStop(0, '#060e1d');
  baseGrad.addColorStop(0.55, '#030814');
  baseGrad.addColorStop(1, '#02040a');
  bctx.fillStyle = baseGrad;
  bctx.fillRect(0, 0, LOGICAL_W, LOGICAL_H);

  const nebulae = [
    { x: 240, y: 290, r: 440, c0: 'rgba(18, 86, 140, 0.16)', c1: 'rgba(14, 116, 144, 0.05)' },
    { x: 1030, y: 420, r: 420, c0: 'rgba(136, 24, 58, 0.14)', c1: 'rgba(159, 18, 57, 0.04)' },
    { x: 640, y: 170, r: 390, c0: 'rgba(55, 48, 163, 0.12)', c1: 'rgba(49, 46, 129, 0.03)' },
    { x: 620, y: 580, r: 360, c0: 'rgba(15, 118, 110, 0.08)', c1: 'rgba(17, 94, 89, 0.02)' },
  ];
  for (const n of nebulae) {
    const g = bctx.createRadialGradient(n.x, n.y, 18, n.x, n.y, n.r);
    g.addColorStop(0, n.c0);
    g.addColorStop(0.55, n.c1);
    g.addColorStop(1, 'rgba(0,0,0,0)');
    bctx.fillStyle = g;
    bctx.fillRect(0, 0, LOGICAL_W, LOGICAL_H);
  }

  for (let i = 0; i < 140; i++) {
    const x = (i * 317 + 71) % LOGICAL_W;
    const y = (i * 193 + 43) % LOGICAL_H;
    const a = 0.08 + ((i * 37) % 100) / 420;
    bctx.fillStyle = `rgba(186, 230, 253, ${a.toFixed(2)})`;
    bctx.fillRect(x, y, 1, 1);
  }

  const vig = bctx.createRadialGradient(LOGICAL_W * 0.5, LOGICAL_H * 0.5, LOGICAL_H * 0.34, LOGICAL_W * 0.5, LOGICAL_H * 0.5, LOGICAL_W * 0.72);
  vig.addColorStop(0, 'rgba(0,0,0,0)');
  vig.addColorStop(1, 'rgba(1, 3, 8, 0.55)');
  bctx.fillStyle = vig;
  bctx.fillRect(0, 0, LOGICAL_W, LOGICAL_H);
  bgCacheDirty = false;
}
rebuildBackgroundCache();

canvas.addEventListener('contextlost', (e) => {
  e.preventDefault();
  bgCacheDirty = true;
  nebulaGrad1 = null;
  nebulaGrad2 = null;
  sprites = null;
  asteroidCache.clear();
});
canvas.addEventListener('contextrestored', () => {
  bgCacheDirty = true;
  nebulaGrad1 = null;
  nebulaGrad2 = null;
  sprites = null;
  asteroidCache.clear();
  syncCanvasResolution();
  rebuildBackgroundCache();
});
bgCache.addEventListener('contextlost', (e) => { e.preventDefault(); bgCacheDirty = true; });
bgCache.addEventListener('contextrestored', () => { bgCacheDirty = true; rebuildBackgroundCache(); });
document.addEventListener('visibilitychange', () => {
  if (!document.hidden) {
    bgCacheDirty = true;
    const now = performance.now();
    lastFrameMs = now;
    fpsFrameCount = 0;
    fpsWindowStartMs = now;
  }
});

let currentHuman = true;
let currentRules = true;
let lastHudTick = -1;
let lastGeneration = 0;
let lastBannerText = '';
let lastLogsText = '';
let bannerBrightUntilMs = 0;
let isFullscreen = false;
let nativeFullscreen = false;
let fsHintDimmed = false;
const shipCardCache = { normal: { key: '', cards: [] }, compact: { key: '', cards: [] } };

// Smooth 1-tick buffered linear interpolation queue
const stateQueue = [];
let fromState = null;
let toState = null;
let interpStartMs = performance.now();
let interpDurationMs = 50;
let lastFrameMs = performance.now();

// Procedural trails, caches & VFX state (all dt-normalized)
const shipTrails = new Map();
const missileTrails = new Map();
const refuelerHeadings = new Map();
const asteroidCache = new Map();
const muzzleFlashes = [];
const shieldRipples = [];
const explosions = [];
const debrisShards = [];
const floatTexts = [];
const particles = [];
const dyingMissiles = [];
let screenShake = 0;
let migrationPulse = 0;
let migrationToast = { text: '', timer: 0 };

// Live held pilot controls (serialized, sequenced event-driven sync – zero stuck keys!)
const heldKeys = new Set();
const heldButtons = { thrust: false, left: false, right: false, fire: false };
const inputClientToken = Math.random().toString(36).slice(2, 10);
let inputSeq = 0;
let lastQueuedIntent = '';
let inputFlushPromise = null;
let inputPending = false;

const ruCharToCode = {
  'ц': 'KeyW', 'w': 'KeyW',
  'ф': 'KeyA', 'a': 'KeyA',
  'в': 'KeyD', 'd': 'KeyD',
  'а': 'Space', 'f': 'Space', ' ': 'Space',
  'ь': 'KeyM', 'm': 'KeyM',
  'з': 'KeyP', 'p': 'KeyP',
  'т': 'KeyN', 'n': 'KeyN',
  'к': 'KeyR', 'r': 'KeyR',
  'м': 'KeyV', 'v': 'KeyV',
};

const starColors = ['#e2e8f0', '#bae6fd', '#fde68a', '#ddd6fe', '#cbd5e1'];
const starLayers = [
  { count: 68, r: 0.68, depth: 0.16, glints: 0 },
  { count: 52, r: 1.05, depth: 0.36, glints: 0 },
  { count: 30, r: 1.55, depth: 0.62, glints: 10 },
].map((cfg, layer) =>
  Array.from({ length: cfg.count }, (_, i) => ({
    x: ((i * (173 + layer * 47) + layer * 97) % LOGICAL_W),
    y: ((i * (113 + layer * 37) + layer * 61) % LOGICAL_H),
    r: cfg.r,
    depth: cfg.depth,
    phase: i * 0.85 + layer * 2.3,
    color: starColors[(i + layer * 2) % starColors.length],
    glint: i < cfg.glints,
  }))
);

function toScreen(bounds, x, y) {
  return [
    ((x - bounds.minX) / Math.max(bounds.width, 1)) * LOGICAL_W,
    (1 - (y - bounds.minY) / Math.max(bounds.height, 1)) * LOGICAL_H,
  ];
}

function lerp(a, b, t) { return a + (b - a) * t; }

function hashString(str) {
  let h = 2166136261;
  for (let i = 0; i < str.length; i++) {
    h ^= str.charCodeAt(i);
    h = Math.imul(h, 16777619);
  }
  return h >>> 0;
}

function makePrng(seed) {
  let a = seed >>> 0;
  return function () {
    a = (a + 0x6D2B79F5) >>> 0;
    let t = Math.imul(a ^ (a >>> 15), 1 | a);
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t;
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
}

function lerpAngle(a, b, t) {
  let diff = (b - a) % (Math.PI * 2);
  if (diff > Math.PI) diff -= Math.PI * 2;
  if (diff < -Math.PI) diff += Math.PI * 2;
  return a + diff * t;
}

function makeOffscreenSprite(logicalW, logicalH, scale, painter) {
  const c = document.createElement('canvas');
  c.width = Math.round(logicalW * scale);
  c.height = Math.round(logicalH * scale);
  const sctx = c.getContext('2d');
  if (!sctx) return c;
  sctx.setTransform(scale, 0, 0, scale, c.width * 0.5, c.height * 0.5);
  painter(sctx);
  return c;
}

function makeGlowDiscSprite(innerCol, midCol) {
  return makeOffscreenSprite(64, 64, 1, (gctx) => {
    const g = gctx.createRadialGradient(0, 0, 0.5, 0, 0, 30);
    g.addColorStop(0, innerCol);
    g.addColorStop(0.42, midCol);
    g.addColorStop(1, 'rgba(0,0,0,0)');
    gctx.fillStyle = g;
    gctx.beginPath(); gctx.arc(0, 0, 30, 0, Math.PI * 2); gctx.fill();
  });
}

function ensureSpriteCache() {
  if (sprites) return sprites;
  const vanguard = makeOffscreenSprite(64, 64, 2, (sctx) => {
    const wingGrad = sctx.createLinearGradient(0, -18, 0, 18);
    wingGrad.addColorStop(0, '#c6d6e8');
    wingGrad.addColorStop(0.48, '#64748b');
    wingGrad.addColorStop(1, '#1e2c40');
    for (const s of [-1, 1]) {
      sctx.fillStyle = wingGrad;
      sctx.beginPath();
      sctx.moveTo(6, 4.6 * s);
      sctx.lineTo(-3.5, 17.6 * s);
      sctx.lineTo(-11, 16.5 * s);
      sctx.lineTo(-14, 8.6 * s);
      sctx.lineTo(-11, 4.2 * s);
      sctx.closePath();
      sctx.fill();
      sctx.strokeStyle = 'rgba(226, 232, 240, 0.34)';
      sctx.lineWidth = 0.8;
      sctx.stroke();

      sctx.fillStyle = '#091322';
      sctx.beginPath();
      sctx.moveTo(3, 6.2 * s);
      sctx.lineTo(-4, 12.6 * s);
      sctx.lineTo(-8, 11.4 * s);
      sctx.lineTo(-3, 5.8 * s);
      sctx.closePath();
      sctx.fill();
      sctx.strokeStyle = 'rgba(34, 211, 238, 0.55)';
      sctx.lineWidth = 0.9;
      sctx.beginPath(); sctx.moveTo(4.2, 6.0 * s); sctx.lineTo(-3.2, 16.2 * s); sctx.stroke();

      sctx.strokeStyle = '#94a3b8';
      sctx.lineWidth = 1.4;
      sctx.beginPath(); sctx.moveTo(-4, 17.2 * s); sctx.lineTo(5.5, 15.2 * s); sctx.stroke();
      sctx.fillStyle = '#38bdf8';
      sctx.beginPath(); sctx.arc(5.8, 15.2 * s, 1.3, 0, Math.PI * 2); sctx.fill();

      sctx.fillStyle = '#1e293b';
      sctx.strokeStyle = '#64748b';
      sctx.lineWidth = 0.8;
      sctx.fillRect(-15.4, (5.6 * s) - 2.3, 4.4, 4.6);
      sctx.strokeRect(-15.4, (5.6 * s) - 2.3, 4.4, 4.6);

      sctx.fillStyle = '#334155';
      sctx.beginPath();
      sctx.moveTo(-6.5, 4.2 * s);
      sctx.lineTo(-16.5, 8.2 * s);
      sctx.lineTo(-15.2, 3.6 * s);
      sctx.closePath();
      sctx.fill();
      sctx.strokeStyle = '#22d3ee';
      sctx.lineWidth = 0.8;
      sctx.beginPath(); sctx.moveTo(-8, 4.9 * s); sctx.lineTo(-15.4, 7.6 * s); sctx.stroke();
    }

    const hullGrad = sctx.createLinearGradient(-14, -6, 18, 6);
    hullGrad.addColorStop(0, '#334155');
    hullGrad.addColorStop(0.38, '#94a9c2');
    hullGrad.addColorStop(0.68, '#e2edf8');
    hullGrad.addColorStop(1, '#475c75');
    sctx.fillStyle = hullGrad;
    sctx.beginPath();
    sctx.moveTo(24, 0);
    sctx.lineTo(13, -4.3);
    sctx.lineTo(1, -5.8);
    sctx.lineTo(-13.5, -4.6);
    sctx.lineTo(-16.2, 0);
    sctx.lineTo(-13.5, 4.6);
    sctx.lineTo(1, 5.8);
    sctx.lineTo(13, 4.3);
    sctx.closePath();
    sctx.fill();
    sctx.strokeStyle = 'rgba(226, 232, 240, 0.52)';
    sctx.lineWidth = 0.85;
    sctx.stroke();

    sctx.strokeStyle = 'rgba(15, 23, 42, 0.65)';
    sctx.lineWidth = 0.7;
    sctx.beginPath();
    sctx.moveTo(14, -3.5); sctx.lineTo(14, 3.5);
    sctx.moveTo(2, -5.2); sctx.lineTo(2, 5.2);
    sctx.moveTo(-6, -4.8); sctx.lineTo(-6, 4.8);
    sctx.stroke();
    sctx.strokeStyle = 'rgba(241, 245, 249, 0.45)';
    sctx.lineWidth = 0.75;
    sctx.beginPath(); sctx.moveTo(-13, -0.4); sctx.lineTo(15, -0.4); sctx.stroke();

    const capGrad = sctx.createLinearGradient(3, -2.6, 13, 2.6);
    capGrad.addColorStop(0, '#040a14');
    capGrad.addColorStop(0.5, '#164e63');
    capGrad.addColorStop(1, '#091526');
    sctx.fillStyle = capGrad;
    sctx.beginPath();
    sctx.ellipse(7.5, 0, 6.0, 2.4, 0, 0, Math.PI * 2);
    sctx.fill();
    sctx.strokeStyle = 'rgba(125, 211, 252, 0.72)';
    sctx.lineWidth = 0.85;
    sctx.beginPath();
    sctx.ellipse(7.5, 0, 6.0, 2.4, 0, -Math.PI * 0.82, -Math.PI * 0.14);
    sctx.stroke();
    sctx.fillStyle = '#e0f2fe';
    sctx.beginPath(); sctx.ellipse(9.8, -0.9, 1.8, 0.65, -0.2, 0, Math.PI * 2); sctx.fill();
  });

  const talon = makeOffscreenSprite(64, 64, 2, (sctx) => {
    const wingGrad = sctx.createLinearGradient(0, -18, 0, 18);
    wingGrad.addColorStop(0, '#4c4052');
    wingGrad.addColorStop(0.5, '#221b26');
    wingGrad.addColorStop(1, '#110d14');
    const plateGrad = sctx.createLinearGradient(-10, -16, 10, 16);
    plateGrad.addColorStop(0, '#f43f5e');
    plateGrad.addColorStop(0.55, '#9f1239');
    plateGrad.addColorStop(1, '#4c0519');

    for (const s of [-1, 1]) {
      sctx.fillStyle = wingGrad;
      sctx.beginPath();
      sctx.moveTo(-2.5, 5.2 * s);
      sctx.lineTo(11.5, 16.8 * s);
      sctx.lineTo(3.2, 17.4 * s);
      sctx.lineTo(-15.0, 11.8 * s);
      sctx.lineTo(-13.2, 5.0 * s);
      sctx.closePath();
      sctx.fill();
      sctx.strokeStyle = 'rgba(244, 63, 94, 0.36)';
      sctx.lineWidth = 0.8;
      sctx.stroke();

      sctx.fillStyle = plateGrad;
      sctx.beginPath();
      sctx.moveTo(9.2, 15.1 * s);
      sctx.lineTo(-9.2, 10.3 * s);
      sctx.lineTo(-5.2, 7.6 * s);
      sctx.lineTo(6.2, 12.6 * s);
      sctx.closePath();
      sctx.fill();

      sctx.strokeStyle = 'rgba(251, 113, 133, 0.65)';
      sctx.lineWidth = 0.9;
      sctx.beginPath();
      sctx.moveTo(-7.5, 7.2 * s); sctx.lineTo(-11.5, 8.6 * s);
      sctx.moveTo(-5.0, 6.8 * s); sctx.lineTo(-9.0, 8.2 * s);
      sctx.stroke();

      sctx.fillStyle = '#19131d';
      sctx.strokeStyle = '#7f1d1d';
      sctx.lineWidth = 0.8;
      sctx.fillRect(-15.5, (6.0 * s) - 2.4, 4.5, 4.8);
      sctx.strokeRect(-15.5, (6.0 * s) - 2.4, 4.5, 4.8);
    }

    const hullGrad = sctx.createLinearGradient(-15, -6, 20, 6);
    hullGrad.addColorStop(0, '#141018');
    hullGrad.addColorStop(0.45, '#3b3242');
    hullGrad.addColorStop(0.75, '#665b6e');
    hullGrad.addColorStop(1, '#261f2b');
    sctx.fillStyle = hullGrad;
    sctx.beginPath();
    sctx.moveTo(15.5, 0);
    sctx.lineTo(22.2, -3.5);
    sctx.lineTo(11, -5.8);
    sctx.lineTo(-13, -6.1);
    sctx.lineTo(-16.8, -2.5);
    sctx.lineTo(-13.8, 0);
    sctx.lineTo(-16.8, 2.5);
    sctx.lineTo(-13, 6.1);
    sctx.lineTo(11, 5.8);
    sctx.lineTo(22.2, 3.5);
    sctx.closePath();
    sctx.fill();
    sctx.strokeStyle = 'rgba(251, 113, 133, 0.48)';
    sctx.lineWidth = 0.85;
    sctx.stroke();

    sctx.strokeStyle = '#f43f5e';
    sctx.lineWidth = 1.1;
    sctx.beginPath();
    sctx.moveTo(13, -4.3); sctx.lineTo(20.5, -3.2);
    sctx.moveTo(13, 4.3); sctx.lineTo(20.5, 3.2);
    sctx.stroke();
    sctx.strokeStyle = 'rgba(9, 7, 12, 0.72)';
    sctx.lineWidth = 0.75;
    sctx.beginPath();
    sctx.moveTo(4, -5.4); sctx.lineTo(4, 5.4);
    sctx.moveTo(-5, -5.8); sctx.lineTo(-5, 5.8);
    sctx.stroke();

    const visGrad = sctx.createLinearGradient(1, -2.5, 13, 2.5);
    visGrad.addColorStop(0, '#1c1008');
    visGrad.addColorStop(0.5, '#78350f');
    visGrad.addColorStop(1, '#451a03');
    sctx.fillStyle = visGrad;
    sctx.beginPath();
    sctx.moveTo(12.8, 0);
    sctx.lineTo(6.5, -2.6);
    sctx.lineTo(0.8, -1.7);
    sctx.lineTo(2.4, 0);
    sctx.lineTo(0.8, 1.7);
    sctx.lineTo(6.5, 2.6);
    sctx.closePath();
    sctx.fill();
    sctx.strokeStyle = '#fbbf24';
    sctx.lineWidth = 0.9;
    sctx.stroke();
    sctx.fillStyle = '#fef08a';
    sctx.beginPath(); sctx.moveTo(11.4, -0.2); sctx.lineTo(6.6, -1.6); sctx.lineTo(4.2, -0.8); sctx.closePath(); sctx.fill();
  });

  const bakeTankerChassis = (isFriendly) => makeOffscreenSprite(64, 64, 2, (sctx) => {
    sctx.strokeStyle = isFriendly ? '#64748b' : '#574844';
    sctx.lineWidth = 2.4;
    sctx.beginPath(); sctx.moveTo(10, 0); sctx.lineTo(19, 0); sctx.stroke();

    sctx.fillStyle = isFriendly ? '#334155' : '#2d2427';
    sctx.fillRect(-13, -2.4, 25, 4.8);
    sctx.strokeStyle = isFriendly ? '#64748b' : '#64504b';
    sctx.lineWidth = 1.6;
    sctx.beginPath();
    sctx.moveTo(-7.5, -6.8); sctx.lineTo(-7.5, 6.8);
    sctx.moveTo(3.5, -6.8); sctx.lineTo(3.5, 6.8);
    sctx.stroke();

    for (const s of [-1, 1]) {
      const ty = 7.0 * s;
      sctx.fillStyle = isFriendly ? '#475569' : '#3a2f32';
      sctx.strokeStyle = isFriendly ? '#94a3b8' : '#785a54';
      sctx.lineWidth = 0.85;
      sctx.beginPath();
      sctx.roundRect(-13.5, ty - 3.3, 24.0, 6.6, 3.0);
      sctx.fill();
      sctx.stroke();

      sctx.fillStyle = '#070d18';
      sctx.fillRect(-10.5, ty - 2.1, 18.0, 4.2);
    }

    const bridgeGrad = sctx.createLinearGradient(5, -3.8, 14, 3.8);
    if (isFriendly) {
      bridgeGrad.addColorStop(0, '#e2e8f0');
      bridgeGrad.addColorStop(0.6, '#64748b');
      bridgeGrad.addColorStop(1, '#334155');
    } else {
      bridgeGrad.addColorStop(0, '#785a54');
      bridgeGrad.addColorStop(0.55, '#4c0519');
      bridgeGrad.addColorStop(1, '#1f181a');
    }
    sctx.fillStyle = bridgeGrad;
    sctx.beginPath();
    sctx.moveTo(14.0, 0);
    sctx.lineTo(10.5, -3.8);
    sctx.lineTo(4.2, -3.5);
    sctx.lineTo(4.2, 3.5);
    sctx.lineTo(10.5, 3.8);
    sctx.closePath();
    sctx.fill();
    sctx.strokeStyle = isFriendly ? 'rgba(94, 234, 212, 0.65)' : 'rgba(251, 146, 60, 0.65)';
    sctx.lineWidth = 0.85;
    sctx.stroke();

    sctx.fillStyle = isFriendly ? '#5eead4' : '#fbbf24';
    sctx.fillRect(9.2, -1.7, 1.7, 3.4);
  });

  const bakeTorpedoSprite = (isFriendly) => makeOffscreenSprite(36, 36, 2, (sctx) => {
    const bloom = sctx.createRadialGradient(3, 0, 0.6, 3, 0, 12.5);
    bloom.addColorStop(0, '#ffffff');
    bloom.addColorStop(0.35, isFriendly ? 'rgba(56, 189, 248, 0.75)' : 'rgba(251, 113, 133, 0.75)');
    bloom.addColorStop(1, 'rgba(0,0,0,0)');
    sctx.fillStyle = bloom;
    sctx.beginPath(); sctx.arc(3, 0, 12.5, 0, Math.PI * 2); sctx.fill();

    sctx.fillStyle = isFriendly ? '#cbd5e1' : '#574852';
    sctx.beginPath();
    sctx.moveTo(9.2, 0);
    sctx.lineTo(3.5, -2.1);
    sctx.lineTo(-8.5, -1.7);
    sctx.lineTo(-9.6, 0);
    sctx.lineTo(-8.5, 1.7);
    sctx.lineTo(3.5, 2.1);
    sctx.closePath();
    sctx.fill();

    sctx.fillStyle = isFriendly ? '#38bdf8' : '#fb7185';
    sctx.beginPath();
    sctx.moveTo(-4.5, -1.6); sctx.lineTo(-9.2, -4.4); sctx.lineTo(-9.5, -1.4); sctx.closePath();
    sctx.moveTo(-4.5, 1.6); sctx.lineTo(-9.2, 4.4); sctx.lineTo(-9.5, 1.4); sctx.closePath();
    sctx.fill();

    sctx.fillStyle = '#ffffff';
    sctx.beginPath(); sctx.ellipse(5.5, 0, 3.0, 1.25, 0, 0, Math.PI * 2); sctx.fill();
  });

  const bakeInterceptorSprite = (isFriendly) => makeOffscreenSprite(64, 64, 2, (sctx) => {
    const mainCol = isFriendly ? '#38bdf8' : '#fb7185';
    const bodyGrad = sctx.createLinearGradient(-14, -10, 22, 10);
    bodyGrad.addColorStop(0, isFriendly ? '#1e293b' : '#261420');
    bodyGrad.addColorStop(0.55, isFriendly ? '#bae6fd' : '#f43f5e');
    bodyGrad.addColorStop(1, isFriendly ? '#e0f2fe' : '#fda4af');
    sctx.fillStyle = bodyGrad;
    sctx.beginPath();
    sctx.moveTo(26, 0);
    sctx.lineTo(2, -5.5);
    sctx.lineTo(-14, -17);
    sctx.lineTo(-10, -4);
    sctx.lineTo(-15, 0);
    sctx.lineTo(-10, 4);
    sctx.lineTo(-14, 17);
    sctx.lineTo(2, 5.5);
    sctx.closePath();
    sctx.fill();
    sctx.strokeStyle = mainCol;
    sctx.lineWidth = 1.0;
    sctx.stroke();
    sctx.fillStyle = isFriendly ? '#0c4a6e' : '#78350f';
    sctx.beginPath(); sctx.ellipse(9, 0, 5.2, 1.9, 0, 0, Math.PI * 2); sctx.fill();
  });

  const bakeCruiserSprite = (isFriendly) => makeOffscreenSprite(76, 76, 2, (sctx) => {
    const trimCol = isFriendly ? '#38bdf8' : '#f43f5e';
    const hullGrad = sctx.createLinearGradient(-20, -16, 24, 16);
    hullGrad.addColorStop(0, isFriendly ? '#1e293b' : '#1f1218');
    hullGrad.addColorStop(0.5, isFriendly ? '#64748b' : '#4c1d2e');
    hullGrad.addColorStop(1, isFriendly ? '#cbd5e1' : '#9f1239');
    sctx.fillStyle = hullGrad;
    sctx.beginPath();
    sctx.moveTo(25, -5.5);
    sctx.lineTo(19, -11.5);
    sctx.lineTo(-6, -18.5);
    sctx.lineTo(-20, -14.5);
    sctx.lineTo(-22, -6);
    sctx.lineTo(-18, 0);
    sctx.lineTo(-22, 6);
    sctx.lineTo(-20, 14.5);
    sctx.lineTo(-6, 18.5);
    sctx.lineTo(19, 11.5);
    sctx.lineTo(25, 5.5);
    sctx.lineTo(16, 3.0);
    sctx.lineTo(16, -3.0);
    sctx.closePath();
    sctx.fill();
    sctx.strokeStyle = trimCol;
    sctx.lineWidth = 1.1;
    sctx.stroke();
    sctx.fillStyle = isFriendly ? '#0284c7' : '#fbbf24';
    sctx.fillRect(-4, -3.8, 12, 7.6);
    sctx.strokeStyle = 'rgba(255,255,255,0.45)';
    sctx.lineWidth = 0.8;
    sctx.strokeRect(-4, -3.8, 12, 7.6);
  });

  sprites = {
    vanguard,
    talon,
    interceptorFriendly: bakeInterceptorSprite(true),
    interceptorEnemy: bakeInterceptorSprite(false),
    cruiserFriendly: bakeCruiserSprite(true),
    cruiserEnemy: bakeCruiserSprite(false),
    tankerFriendly: bakeTankerChassis(true),
    tankerEnemy: bakeTankerChassis(false),
    torpedoFriendly: bakeTorpedoSprite(true),
    torpedoEnemy: bakeTorpedoSprite(false),
    glowCyan: makeGlowDiscSprite('rgba(224, 242, 254, 0.95)', 'rgba(56, 189, 248, 0.52)'),
    glowRose: makeGlowDiscSprite('rgba(254, 243, 199, 0.95)', 'rgba(244, 63, 94, 0.54)'),
    glowTeal: makeGlowDiscSprite('rgba(204, 251, 241, 0.95)', 'rgba(45, 212, 191, 0.58)'),
    glowAmber: makeGlowDiscSprite('rgba(254, 243, 199, 0.95)', 'rgba(249, 115, 22, 0.58)'),
    glowExplode: makeGlowDiscSprite('rgba(255, 255, 255, 1)', 'rgba(251, 146, 60, 0.72)'),
  };
  return sprites;
}

function bakeAsteroidSprites(model, isVolcanic) {
  const baseMr = 44;
  const lightAng = -2.356;
  const lx = Math.cos(lightAng) * baseMr * 0.42;
  const ly = Math.sin(lightAng) * baseMr * 0.42;

  const traceRock = (sctx) => {
    sctx.beginPath();
    for (let i = 0; i < model.verts.length; i++) {
      const vx = model.verts[i].x * baseMr;
      const vy = model.verts[i].y * baseMr;
      if (i === 0) sctx.moveTo(vx, vy); else sctx.lineTo(vx, vy);
    }
    sctx.closePath();
  };

  model.baseSprite = makeOffscreenSprite(128, 128, 1, (sctx) => {
    traceRock(sctx);
    const rockGrad = sctx.createRadialGradient(lx, ly, baseMr * 0.08, lx * 0.15, ly * 0.15, baseMr * 1.48);
    if (isVolcanic) {
      rockGrad.addColorStop(0, '#784c40');
      rockGrad.addColorStop(0.52, '#3b2423');
      rockGrad.addColorStop(1, '#0d0708');
    } else {
      rockGrad.addColorStop(0, '#909bad');
      rockGrad.addColorStop(0.50, '#4b5563');
      rockGrad.addColorStop(1, '#0e131d');
    }
    sctx.fillStyle = rockGrad;
    sctx.fill();

    sctx.save();
    sctx.clip();

    sctx.strokeStyle = 'rgba(255, 255, 255, 0.08)';
    sctx.lineWidth = 1.2;
    for (const fc of model.facets) {
      sctx.beginPath();
      sctx.moveTo(fc.x1 * baseMr, fc.y1 * baseMr);
      sctx.lineTo(fc.x2 * baseMr, fc.y2 * baseMr);
      sctx.stroke();
    }

    for (const cr of model.craters) {
      const cx = cr.x * baseMr;
      const cy = cr.y * baseMr;
      const crR = cr.r * baseMr;
      sctx.save();
      sctx.translate(cx, cy);
      sctx.rotate(cr.tilt);
      sctx.scale(1, cr.squash);
      sctx.fillStyle = isVolcanic ? 'rgba(10, 5, 6, 0.56)' : 'rgba(9, 13, 22, 0.54)';
      sctx.beginPath(); sctx.arc(0, 0, crR, 0, Math.PI * 2); sctx.fill();
      sctx.strokeStyle = isVolcanic ? 'rgba(180, 120, 100, 0.34)' : 'rgba(195, 210, 230, 0.32)';
      sctx.lineWidth = 1.2;
      sctx.beginPath();
      sctx.arc(0, 0, crR, lightAng - cr.tilt + Math.PI * 0.55, lightAng - cr.tilt + Math.PI * 1.45);
      sctx.stroke();
      sctx.restore();
    }
    sctx.restore();

    traceRock(sctx);
    const rimGrad = sctx.createLinearGradient(lx * 2.1, ly * 2.1, -lx * 2.1, -ly * 2.1);
    rimGrad.addColorStop(0, isVolcanic ? 'rgba(253, 186, 116, 0.62)' : 'rgba(226, 232, 240, 0.52)');
    rimGrad.addColorStop(0.55, 'rgba(100, 116, 139, 0.18)');
    rimGrad.addColorStop(1, 'rgba(15, 23, 42, 0.65)');
    sctx.strokeStyle = rimGrad;
    sctx.lineWidth = 1.8;
    sctx.stroke();
  });

  if (isVolcanic && model.fissures.length > 0) {
    model.magmaSprite = makeOffscreenSprite(128, 128, 1, (sctx) => {
      traceRock(sctx);
      sctx.clip();
      sctx.lineCap = 'round';
      sctx.lineJoin = 'round';
      for (const f of model.fissures) {
        sctx.strokeStyle = 'rgba(249, 115, 22, 0.85)';
        sctx.lineWidth = 4.5;
        sctx.beginPath();
        sctx.moveTo(f[0].x * baseMr, f[0].y * baseMr);
        sctx.lineTo(f[1].x * baseMr, f[1].y * baseMr);
        sctx.lineTo(f[2].x * baseMr, f[2].y * baseMr);
        sctx.stroke();

        sctx.strokeStyle = 'rgba(254, 240, 138, 0.96)';
        sctx.lineWidth = 1.6;
        sctx.beginPath();
        sctx.moveTo(f[0].x * baseMr, f[0].y * baseMr);
        sctx.lineTo(f[1].x * baseMr, f[1].y * baseMr);
        sctx.lineTo(f[2].x * baseMr, f[2].y * baseMr);
        sctx.stroke();
      }
    });
  }
}

function getOrCreateAsteroidModel(id, isVolcanic) {
  let model = asteroidCache.get(id);
  if (model) return model;
  const rng = makePrng(hashString(id));
  const vertexCount = 11 + Math.floor(rng() * 3);
  const verts = [];
  for (let i = 0; i < vertexCount; i++) {
    const baseAng = (i / vertexCount) * Math.PI * 2;
    const ang = baseAng + (rng() - 0.5) * 0.24;
    const rad = 0.72 + rng() * 0.34;
    verts.push({ x: Math.cos(ang) * rad, y: Math.sin(ang) * rad });
  }
  const craters = [];
  const craterCount = 3 + Math.floor(rng() * 2);
  for (let i = 0; i < craterCount; i++) {
    const cAng = rng() * Math.PI * 2;
    const cDist = 0.14 + rng() * 0.40;
    craters.push({
      x: Math.cos(cAng) * cDist,
      y: Math.sin(cAng) * cDist,
      r: 0.13 + rng() * 0.14,
      squash: 0.72 + rng() * 0.24,
      tilt: rng() * Math.PI,
    });
  }
  const facets = [];
  for (let i = 0; i < 3; i++) {
    const a1 = rng() * Math.PI * 2;
    const a2 = a1 + 1.1 + rng() * 1.4;
    facets.push({
      x1: Math.cos(a1) * (0.2 + rng() * 0.4), y1: Math.sin(a1) * (0.2 + rng() * 0.4),
      x2: Math.cos(a2) * (0.3 + rng() * 0.45), y2: Math.sin(a2) * (0.3 + rng() * 0.45),
    });
  }
  const fissures = [];
  if (isVolcanic) {
    const fCount = 3 + Math.floor(rng() * 3);
    for (let i = 0; i < fCount; i++) {
      const ang = (i / fCount) * Math.PI * 2 + (rng() - 0.5) * 0.6;
      const midR = 0.34 + rng() * 0.20;
      const midAng = ang + (rng() - 0.5) * 0.45;
      const endR = 0.72 + rng() * 0.18;
      fissures.push([
        { x: (rng() - 0.5) * 0.18, y: (rng() - 0.5) * 0.18 },
        { x: Math.cos(midAng) * midR, y: Math.sin(midAng) * midR },
        { x: Math.cos(ang) * endR, y: Math.sin(ang) * endR },
      ]);
    }
  }
  const spinDir = rng() < 0.5 ? -1 : 1;
  model = {
    verts,
    craters,
    facets,
    fissures,
    phase: rng() * Math.PI * 2,
    spinSpeed: spinDir * (0.00045 + rng() * 0.00075),
    baseSprite: null,
    magmaSprite: null,
  };
  bakeAsteroidSprites(model, isVolcanic);
  asteroidCache.set(id, model);
  return model;
}

function triggerMigrationVisual(workerLabel) {
  migrationPulse = 1.0;
  migrationToast = { text: `THREAD MIGRATION // ${workerLabel}`, timer: 1.5 };
  const ids = ['badge-worker', 'fs-badge-worker', 'canvas-wrap'];
  for (const id of ids) {
    const el = document.getElementById(id);
    if (el) el.classList.add('migrated');
  }
  setTimeout(() => {
    for (const id of ids) {
      const el = document.getElementById(id);
      if (el) el.classList.remove('migrated');
    }
  }, 650);
}

function spawnImpactVfx(bounds, imp) {
  if (document.hidden) return;
  const [sx, sy] = toScreen(bounds, imp.x, imp.y);
  const fatal = !!imp.fatal;
  const shieldHit = (imp.shieldDamage || 0) > 0;
  const hullHit = (imp.hullDamage || 0) > 0;

  if (shieldHit && imp.shipId) {
    if (shieldRipples.length >= 12) shieldRipples.shift();
    shieldRipples.push({
      shipId: imp.shipId,
      fleetIndex: imp.fleetIndex || 0,
      age: 0,
      duration: 0.42,
    });
  }

  if (explosions.length >= 24) explosions.shift();
  explosions.push({
    x: sx, y: sy, r: 5, maxR: fatal ? 86 : (hullHit ? 46 : 34),
    alpha: 1.0,
    coreAlpha: fatal ? 1.0 : 0.78,
    color: fatal ? '#fb7185' : (hullHit ? '#f97316' : '#38bdf8'),
    ring2R: 3, ring2MaxR: fatal ? 58 : 26,
  });

  if (floatTexts.length >= 24) floatTexts.shift();
  floatTexts.push({
    x: sx, y: sy - 24,
    text: `-${imp.damage}`,
    color: fatal ? '#fda4af' : (hullHit ? '#fde047' : '#7dd3fc'),
    alpha: 1.0, vy: -46,
  });
  screenShake = Math.min(10, screenShake + (fatal ? 7.5 : (hullHit ? 4.0 : 2.2)));

  const count = fatal ? 32 : 14;
  for (let p = 0; p < count; p++) {
    if (particles.length >= 180) particles.shift();
    const ang = (p / count) * Math.PI * 2 + (Math.random() - 0.5) * 0.45;
    const spd = 85 + Math.random() * (fatal ? 230 : 135);
    particles.push({
      x: sx, y: sy, vx: Math.cos(ang) * spd, vy: Math.sin(ang) * spd,
      life: fatal ? 0.65 : 0.38, maxLife: fatal ? 0.65 : 0.38,
      size: fatal ? 2.4 : 1.7, streak: true,
      color: p % 3 === 0 ? '#fef08a' : (fatal || hullHit ? '#fb7185' : '#38bdf8'),
    });
  }

  if (fatal) {
    const shards = 8;
    for (let k = 0; k < shards; k++) {
      if (debrisShards.length >= 48) debrisShards.shift();
      const ang = (k / shards) * Math.PI * 2 + Math.random() * 0.5;
      const spd = 45 + Math.random() * 115;
      debrisShards.push({
        x: sx, y: sy, vx: Math.cos(ang) * spd, vy: Math.sin(ang) * spd,
        rot: Math.random() * Math.PI * 2, vrot: (Math.random() - 0.5) * 9,
        size: 4 + Math.random() * 4.5,
        life: 0.95, maxLife: 0.95,
        color: imp.fleetIndex === 0 ? '#94a3b8' : '#7f1d1d',
      });
    }
  }
}

function prepareTransitionVfx(prev, next) {
  if (!prev || !next || next.tick <= prev.tick) return;

  // Detect newly launched missiles for crisp muzzle flashes
  const prevMsIds = new Set((prev.missiles || []).map(m => m.id));
  if (!document.hidden) {
    for (const nm of (next.missiles || [])) {
      if (!prevMsIds.has(nm.id) && next.bounds) {
        if (muzzleFlashes.length >= 20) muzzleFlashes.shift();
        const [mx, my] = toScreen(next.bounds, nm.x - nm.vx * 0.85, nm.y - nm.vy * 0.85);
        muzzleFlashes.push({
          x: mx, y: my, fleetIndex: nm.fleetIndex, age: 0, duration: 0.12,
        });
      }
    }
  }

  // Keep missiles that hit/despawned visible while flying smoothly into their endpoint
  const nextIds = new Set((next.missiles || []).map(m => m.id));
  for (const pm of (prev.missiles || [])) {
    if (!nextIds.has(pm.id)) {
      const trailPts = missileTrails.get(pm.id) || [];
      missileTrails.delete(pm.id);
      if (!document.hidden) {
        if (dyingMissiles.length >= 24) dyingMissiles.shift();
        dyingMissiles.push({
          startX: pm.x, startY: pm.y,
          endX: pm.x + pm.vx, endY: pm.y + pm.vy,
          vx: pm.vx, vy: pm.vy,
          fleetIndex: pm.fleetIndex,
          weaponType: pm.weaponType || 'rapid-plasma',
          trail: trailPts,
          age: 0, duration: (next.tickMs || 50) / 1000,
        });
      }
    }
  }

  // Defer impact explosions to ~70% of tick slide so hit aligns with torpedo arrival
  if (!document.hidden) {
    const expectedSessionId = next.sessionId;
    for (const imp of (next.impacts || [])) {
      const delayMs = Math.round((next.tickMs || 50) * 0.70);
      setTimeout(() => {
        if (!document.hidden && toState && toState.bounds && toState.sessionId === expectedSessionId) {
          spawnImpactVfx(toState.bounds, imp);
        }
      }, delayMs);
    }
  }
}

function chooseInterpDuration(tickMs, queueLen) {
  const base = tickMs || 50;
  if (queueLen >= 2) return base * 0.84;
  if (queueLen === 1) return base;
  return base * 1.04;
}

function enqueueServerState(next) {
  if (!next || !next.bounds) return;

  const isNewSession = !toState || (next.sessionId && toState.sessionId && next.sessionId !== toState.sessionId);
  if (isNewSession) {
    stateQueue.length = 0;
    dyingMissiles.length = 0;
    explosions.length = 0;
    debrisShards.length = 0;
    floatTexts.length = 0;
    particles.length = 0;
    muzzleFlashes.length = 0;
    shieldRipples.length = 0;
    shipTrails.clear();
    missileTrails.clear();
    refuelerHeadings.clear();
    asteroidCache.clear();
    fromState = next;
    toState = next;
    interpStartMs = performance.now();
    interpDurationMs = next.tickMs || 50;
    lastHudTick = -1;
    lastGeneration = next.generation || 0;
    updateHud(next);
    return;
  }

  // Discard stale out-of-order /api/state packets before touching generation or HUD
  const latestKnownTick = stateQueue.length > 0 ? stateQueue[stateQueue.length - 1].tick : toState.tick;
  if (next.tick < latestKnownTick) {
    return;
  }

  const nextGen = next.generation || 0;
  if (nextGen > lastGeneration) {
    triggerMigrationVisual(`${next.workerId} #${next.threadId} (G${nextGen})`);
    lastGeneration = nextGen;
  }

  if (next.tick === latestKnownTick) {
    if (stateQueue.length > 0 && stateQueue[stateQueue.length - 1].tick === next.tick) {
      stateQueue[stateQueue.length - 1] = next;
    } else if (toState.tick === next.tick) {
      toState = next;
      if (fromState && fromState.tick === next.tick) fromState = next;
    }
    updateHud(next);
    return;
  }

  if (stateQueue.length === 0 && fromState === toState) {
    prepareTransitionVfx(toState, next);
    fromState = toState;
    toState = next;
    interpStartMs = performance.now();
    interpDurationMs = chooseInterpDuration(next.tickMs, 0);
    updateHud(next);
    return;
  }

  stateQueue.push(next);
  if (stateQueue.length > 5) {
    while (stateQueue.length > 2) {
      fromState = toState;
      toState = stateQueue.shift();
    }
    interpStartMs = performance.now();
    interpDurationMs = chooseInterpDuration(toState.tickMs, stateQueue.length);
  }
  updateHud(next);
}

function advanceInterpolationWindow(now) {
  if (!toState) return 1;
  const elapsed = now - interpStartMs;
  if (elapsed >= interpDurationMs) {
    if (stateQueue.length > 0) {
      const next = stateQueue.shift();
      prepareTransitionVfx(toState, next);
      fromState = toState;
      toState = next;
      const overshoot = Math.min(elapsed - interpDurationMs, interpDurationMs * 0.45);
      interpDurationMs = chooseInterpDuration(toState.tickMs, stateQueue.length);
      interpStartMs = now - overshoot;
      return Math.max(0, Math.min(1, (now - interpStartMs) / interpDurationMs));
    }
    // Gentle bounded micro-extrapolation (up to +25% tick) absorbs Windows timer jitter with zero micro-freeze!
    if (!toState.paused && !toState.waitingStart && toState.status === 'Running' && elapsed < interpDurationMs + 85) {
      return Math.min(1.25, elapsed / Math.max(1, interpDurationMs));
    }
    fromState = toState;
    return 1;
  }
  return Math.max(0, Math.min(1, elapsed / interpDurationMs));
}

function drawShipRibbonTrails(now) {
  ctx.save();
  ctx.globalCompositeOperation = 'lighter';
  ctx.lineCap = 'round';
  for (const [, trail] of shipTrails) {
    const pts = trail.pts;
    if (pts.length < 2) continue;
    const isFriendly = trail.fleetIndex === 0;
    const offset = isFriendly ? 5.6 : 6.0;
    const outerCol = isFriendly ? '#38bdf8' : '#f43f5e';
    const coreCol = isFriendly ? '#e0f2fe' : '#fef3c7';
    for (const side of [-1, 1]) {
      for (let i = 1; i < pts.length; i++) {
        const p0 = pts[i - 1];
        const p1 = pts[i];
        const age0 = (now - p0.t) / 360;
        const age1 = (now - p1.t) / 360;
        const f = Math.max(0, 1 - (age0 + age1) * 0.5);
        if (f <= 0.01) continue;
        const x0 = p0.x + p0.latX * offset * side;
        const y0 = p0.y + p0.latY * offset * side;
        const x1 = p1.x + p1.latX * offset * side;
        const y1 = p1.y + p1.latY * offset * side;
        const boost = p1.moved ? 1.0 : 0.32;
        ctx.strokeStyle = outerCol;
        ctx.globalAlpha = f * f * 0.28 * boost;
        ctx.lineWidth = Math.max(1, 5.2 * f);
        ctx.beginPath(); ctx.moveTo(x0, y0); ctx.lineTo(x1, y1); ctx.stroke();

        ctx.strokeStyle = coreCol;
        ctx.globalAlpha = f * f * 0.55 * boost;
        ctx.lineWidth = Math.max(0.6, 1.9 * f);
        ctx.beginPath(); ctx.moveTo(x0, y0); ctx.lineTo(x1, y1); ctx.stroke();
      }
    }
  }
  ctx.restore();
}

function drawVanguardFighter(now, moved) {
  const sp = ensureSpriteCache();
  // 1. Live flickering twin ion thruster plumes (additive, zero gradient allocs)
  ctx.save();
  ctx.globalCompositeOperation = 'lighter';
  const plumeLen = moved ? (15.5 + Math.sin(now * 0.055) * 4.2) : (5.5 + Math.sin(now * 0.022) * 1.3);
  const glowR = moved ? 11.5 : 5.5;
  for (const ey of [-5.6, 5.6]) {
    ctx.drawImage(sp.glowCyan, -14.5 - glowR, ey - glowR, glowR * 2, glowR * 2);
    ctx.fillStyle = 'rgba(56, 189, 248, 0.72)';
    ctx.beginPath();
    ctx.moveTo(-14.2, ey - 2.4);
    ctx.lineTo(-14.5 - plumeLen, ey);
    ctx.lineTo(-14.2, ey + 2.4);
    ctx.closePath();
    ctx.fill();
    ctx.fillStyle = 'rgba(240, 249, 255, 0.92)';
    ctx.beginPath();
    ctx.moveTo(-14.2, ey - 1.2);
    ctx.lineTo(-14.5 - plumeLen * 0.58, ey);
    ctx.lineTo(-14.2, ey + 1.2);
    ctx.closePath();
    ctx.fill();
  }
  ctx.restore();

  // 2. Pre-rendered crisp 2x Vanguard Mk.IV metallic hull sprite (1 GPU blit)
  ctx.drawImage(sp.vanguard, -32, -32, 64, 64);
}

function drawCrimsonTalon(now, moved) {
  const sp = ensureSpriteCache();
  // 1. Live flickering twin crimson-orange plasma thrusters (additive, zero gradient allocs)
  ctx.save();
  ctx.globalCompositeOperation = 'lighter';
  const plumeLen = moved ? (16 + Math.sin(now * 0.06) * 4.4) : (5.5 + Math.sin(now * 0.025) * 1.4);
  const glowR = moved ? 11.5 : 5.5;
  for (const ey of [-6.0, 6.0]) {
    ctx.drawImage(sp.glowRose, -14.5 - glowR, ey - glowR, glowR * 2, glowR * 2);
    ctx.fillStyle = 'rgba(251, 113, 133, 0.74)';
    ctx.beginPath();
    ctx.moveTo(-14.2, ey - 2.4);
    ctx.lineTo(-14.5 - plumeLen, ey);
    ctx.lineTo(-14.2, ey + 2.4);
    ctx.closePath();
    ctx.fill();
    ctx.fillStyle = 'rgba(254, 243, 199, 0.94)';
    ctx.beginPath();
    ctx.moveTo(-14.2, ey - 1.2);
    ctx.lineTo(-14.5 - plumeLen * 0.58, ey);
    ctx.lineTo(-14.2, ey + 1.2);
    ctx.closePath();
    ctx.fill();
  }
  ctx.restore();

  // 2. Pre-rendered crisp 2x Crimson Talon predator hull sprite (1 GPU blit)
  ctx.drawImage(sp.talon, -32, -32, 64, 64);
}

function drawRefuelerTanker(now, r, refAng, moved) {
  const sp = ensureSpriteCache();
  const isFriendly = r.fleetIndex === 0;
  const fillFrac = Math.max(0, Math.min(1, (r.reserve || 0) / Math.max(r.capacity || 1, 1)));
  const activeBeam = r.state === 'Transferring' || r.state === 'Docking';

  ctx.save();
  ctx.rotate(-refAng);

  // 1. Aft micro-thrusters when cruising (zero gradient allocs)
  if (moved || activeBeam) {
    ctx.save();
    ctx.globalCompositeOperation = 'lighter';
    const len = moved ? (9 + Math.sin(now * 0.04) * 2.5) : 4.5;
    for (const ty of [-6.8, 6.8]) {
      ctx.fillStyle = isFriendly ? 'rgba(45, 212, 191, 0.62)' : 'rgba(249, 115, 22, 0.62)';
      ctx.beginPath();
      ctx.moveTo(-13.2, ty - 2.0); ctx.lineTo(-13.5 - len, ty); ctx.lineTo(-13.2, ty + 2.0);
      ctx.closePath(); ctx.fill();
      ctx.fillStyle = isFriendly ? 'rgba(204, 251, 241, 0.88)' : 'rgba(254, 243, 199, 0.88)';
      ctx.beginPath();
      ctx.moveTo(-13.2, ty - 1.0); ctx.lineTo(-13.5 - len * 0.55, ty); ctx.lineTo(-13.2, ty + 1.0);
      ctx.closePath(); ctx.fill();
    }
    ctx.restore();
  }

  // 2. Pre-rendered 2x faction tanker chassis sprite (1 GPU blit)
  ctx.drawImage(isFriendly ? sp.tankerFriendly : sp.tankerEnemy, -32, -32, 64, 64);

  // 3. Live emitter tip glow
  ctx.fillStyle = activeBeam ? (isFriendly ? '#5eead4' : '#fbbf24') : (isFriendly ? '#0f766e' : '#9a3412');
  ctx.beginPath(); ctx.arc(19.5, 0, activeBeam ? 2.8 : 2.0, 0, Math.PI * 2); ctx.fill();

  // 4. Live pressurized cryo-fuel levels inside the two glass tanks + clamping collars
  const collarCol = isFriendly ? '#1e293b' : '#1f181a';
  const topLiquid = isFriendly ? '#5eead4' : '#fbbf24';
  const botLiquid = isFriendly ? '#0d9488' : '#ea580c';
  for (const s of [-1, 1]) {
    const ty = 7.0 * s;
    if (fillFrac > 0.01) {
      const liquidW = 18.0 * fillFrac;
      ctx.fillStyle = botLiquid;
      ctx.fillRect(-10.5, ty - 2.0, liquidW, 4.0);
      ctx.fillStyle = topLiquid;
      ctx.fillRect(-10.5, ty - 2.0, liquidW, 2.0);
    }

    ctx.fillStyle = collarCol;
    ctx.fillRect(-6.2, ty - 3.3, 1.5, 6.6);
    ctx.fillRect(-0.8, ty - 3.3, 1.5, 6.6);
    ctx.fillRect(4.6, ty - 3.3, 1.5, 6.6);
    ctx.strokeStyle = 'rgba(255, 255, 255, 0.34)';
    ctx.lineWidth = 0.65;
    ctx.beginPath(); ctx.moveTo(-9.8, ty - 1.3); ctx.lineTo(6.8, ty - 1.3); ctx.stroke();
  }

  // 5. Rhythmic double-strobe navigation beacon (cached glow disc)
  const strobePhase = (now % 1400) / 1400;
  const strobeOn = (strobePhase < 0.08) || (strobePhase > 0.16 && strobePhase < 0.24);
  if (strobeOn) {
    ctx.save();
    ctx.globalCompositeOperation = 'lighter';
    ctx.drawImage(isFriendly ? sp.glowTeal : sp.glowAmber, -2 - 8, -8, 16, 16);
    ctx.restore();
  }
  ctx.fillStyle = strobeOn ? '#ffffff' : (isFriendly ? '#0d9488' : '#c2410c');
  ctx.beginPath(); ctx.arc(-2, 0, 1.5, 0, Math.PI * 2); ctx.fill();

  ctx.restore();
}

function drawAsteroid(now, dt, m, mx, my, mr, tailDx, tailDy) {
  const isVolcanic = m.force >= 80;
  const model = getOrCreateAsteroidModel(m.id, isVolcanic);
  const rot = now * model.spinSpeed + model.phase;

  // Lightweight two-pass dust / ember wake (zero per-frame gradient allocations)
  ctx.save();
  ctx.lineCap = 'round';
  ctx.strokeStyle = isVolcanic ? 'rgba(249, 115, 22, 0.16)' : 'rgba(148, 163, 184, 0.10)';
  ctx.lineWidth = mr * 1.1;
  ctx.beginPath(); ctx.moveTo(mx, my); ctx.lineTo(mx - tailDx, my - tailDy); ctx.stroke();
  ctx.strokeStyle = isVolcanic ? 'rgba(251, 146, 60, 0.28)' : 'rgba(148, 163, 184, 0.18)';
  ctx.lineWidth = mr * 0.65;
  ctx.beginPath(); ctx.moveTo(mx, my); ctx.lineTo(mx - tailDx * 0.52, my - tailDy * 0.52); ctx.stroke();
  ctx.restore();

  if (isVolcanic && !document.hidden && Math.random() < dt * 12) {
    if (particles.length >= 180) particles.shift();
    particles.push({
      x: mx + (Math.random() - 0.5) * mr * 0.9,
      y: my + (Math.random() - 0.5) * mr * 0.9,
      vx: -tailDx * 0.45 + (Math.random() - 0.5) * 18,
      vy: -tailDy * 0.45 + (Math.random() - 0.5) * 18,
      life: 0.48, maxLife: 0.48, size: 1.5, streak: false,
      color: Math.random() < 0.5 ? '#fb923c' : '#fde047',
    });
  }

  // Blit pre-rendered 3D-lit cratered rocky sprite (ZERO per-frame ctx.clip() or craters loop!)
  const half = mr * (64 / 44);
  ctx.save();
  ctx.translate(mx, my);
  ctx.rotate(rot);
  if (model.baseSprite) {
    ctx.drawImage(model.baseSprite, -half, -half, half * 2, half * 2);
  }

  if (isVolcanic && model.magmaSprite) {
    const pulse = 0.72 + 0.28 * Math.sin(now * 0.006 + model.phase);
    ctx.globalCompositeOperation = 'lighter';
    ctx.globalAlpha = pulse;
    ctx.drawImage(model.magmaSprite, -half, -half, half * 2, half * 2);
  }
  ctx.restore();
}

function drawShipHull(now, moved, isFriendly, shipClass) {
  const sp = ensureSpriteCache();
  if (shipClass === 'rt-interceptor' || shipClass === 'interceptor') {
    ctx.save();
    ctx.globalCompositeOperation = 'lighter';
    const pLen = moved ? (18 + Math.sin(now * 0.07) * 4.5) : 6;
    const gSpr = isFriendly ? sp.glowCyan : sp.glowRose;
    ctx.drawImage(gSpr, -24, -10, 20, 20);
    ctx.fillStyle = isFriendly ? 'rgba(56,189,248,0.85)' : 'rgba(251,113,133,0.85)';
    ctx.beginPath(); ctx.moveTo(-14, -3); ctx.lineTo(-14 - pLen, 0); ctx.lineTo(-14, 3); ctx.closePath(); ctx.fill();
    ctx.restore();
    ctx.drawImage(isFriendly ? sp.interceptorFriendly : sp.interceptorEnemy, -32, -32, 64, 64);
    return;
  }
  if (shipClass === 'rt-cruiser' || shipClass === 'cruiser') {
    ctx.save();
    ctx.globalCompositeOperation = 'lighter';
    const pLen = moved ? (14 + Math.sin(now * 0.045) * 3.0) : 5;
    const gSpr = isFriendly ? sp.glowCyan : sp.glowRose;
    for (const ey of [-9, 0, 9]) {
      ctx.drawImage(gSpr, -28, ey - 7, 14, 14);
      ctx.fillStyle = isFriendly ? 'rgba(56,189,248,0.72)' : 'rgba(251,113,133,0.72)';
      ctx.beginPath(); ctx.moveTo(-20, ey - 2.2); ctx.lineTo(-20 - pLen, ey); ctx.lineTo(-20, ey + 2.2); ctx.closePath(); ctx.fill();
    }
    ctx.restore();
    ctx.drawImage(isFriendly ? sp.cruiserFriendly : sp.cruiserEnemy, -38, -38, 76, 76);
    return;
  }
  if (isFriendly) {
    drawVanguardFighter(now, moved);
  } else {
    drawCrimsonTalon(now, moved);
  }
}

function drawTorpedo(px, py, vx, vy, fleetIndex, trailPts, weaponType) {
  const sp = ensureSpriteCache();
  const isFriendly = fleetIndex === 0;
  const ang = Math.atan2(-vy, vx);
  const isLaser = weaponType === 'rt-laser' || weaponType === 'pulse-laser';
  const isHeavyTorp = weaponType === 'rt-torpedo' || weaponType === 'plasma-torpedo';

  if (trailPts && trailPts.length >= 2) {
    ctx.save();
    ctx.globalCompositeOperation = 'lighter';
    ctx.lineCap = 'round';
    const outerCol = isLaser
      ? (isFriendly ? '#2dd4bf' : '#fbbf24')
      : (isHeavyTorp ? (isFriendly ? '#a78bfa' : '#f97316') : (isFriendly ? '#38bdf8' : '#fb7185'));
    const coreCol = isFriendly ? '#e0f2fe' : '#fef3c7';
    for (let i = 1; i < trailPts.length; i++) {
      const f = i / (trailPts.length - 1);
      ctx.strokeStyle = outerCol;
      ctx.globalAlpha = f * f * (isLaser ? 0.62 : 0.45);
      ctx.lineWidth = (isLaser ? 1.2 : (isHeavyTorp ? 2.4 : 1.5)) + f * (isHeavyTorp ? 6.8 : 4.8);
      ctx.beginPath();
      ctx.moveTo(trailPts[i - 1].x, trailPts[i - 1].y);
      ctx.lineTo(trailPts[i].x, trailPts[i].y);
      ctx.stroke();

      ctx.strokeStyle = coreCol;
      ctx.globalAlpha = f * f * 0.78;
      ctx.lineWidth = 0.8 + f * (isHeavyTorp ? 2.2 : 1.5);
      ctx.beginPath();
      ctx.moveTo(trailPts[i - 1].x, trailPts[i - 1].y);
      ctx.lineTo(trailPts[i].x, trailPts[i].y);
      ctx.stroke();
    }
    ctx.restore();
  }

  ctx.save();
  ctx.translate(px, py);
  ctx.rotate(ang);
  if (isLaser) {
    ctx.globalCompositeOperation = 'lighter';
    ctx.fillStyle = isFriendly ? '#2dd4bf' : '#fbbf24';
    ctx.fillRect(-14, -2.1, 28, 4.2);
    ctx.fillStyle = '#ffffff';
    ctx.fillRect(-10, -0.9, 22, 1.8);
  } else if (isHeavyTorp) {
    ctx.drawImage(isFriendly ? sp.torpedoFriendly : sp.torpedoEnemy, -23, -23, 46, 46);
    ctx.globalCompositeOperation = 'lighter';
    ctx.drawImage(isFriendly ? sp.glowTeal : sp.glowAmber, -10, -10, 20, 20);
  } else {
    ctx.drawImage(isFriendly ? sp.torpedoFriendly : sp.torpedoEnemy, -18, -18, 36, 36);
  }
  ctx.restore();
}

function drawHexShieldRipple(sx, sy, fleetIndex, frac) {
  const alpha = Math.sin(frac * Math.PI) * (1 - frac * 0.35);
  if (alpha <= 0.01) return;
  const col = fleetIndex === 0 ? `rgba(125, 211, 252, ${(alpha * 0.85).toFixed(3)})` : `rgba(253, 164, 175, ${(alpha * 0.85).toFixed(3)})`;

  ctx.save();
  ctx.globalCompositeOperation = 'lighter';
  ctx.beginPath();
  ctx.arc(sx, sy, 29, 0, Math.PI * 2);
  ctx.clip();

  // 7-cell hexagonal energy lattice
  const hexR = 6.6;
  const dx = hexR * 1.5;
  const dy = hexR * Math.sqrt(3);
  const centers = [
    [0, 0], [dx, dy * 0.5], [dx, -dy * 0.5], [-dx, dy * 0.5], [-dx, -dy * 0.5], [0, dy], [0, -dy],
  ];
  ctx.strokeStyle = col;
  ctx.lineWidth = 1.2;
  for (const [ox, oy] of centers) {
    ctx.beginPath();
    for (let k = 0; k < 6; k++) {
      const a = (k / 6) * Math.PI * 2;
      const hx = sx + ox + Math.cos(a) * hexR;
      const hy = sy + oy + Math.sin(a) * hexR;
      if (k === 0) ctx.moveTo(hx, hy); else ctx.lineTo(hx, hy);
    }
    ctx.closePath();
    ctx.stroke();
  }

  // Expanding shock ring inside shield dome
  ctx.strokeStyle = fleetIndex === 0 ? `rgba(224, 242, 254, ${(alpha * 0.9).toFixed(3)})` : `rgba(254, 243, 199, ${(alpha * 0.9).toFixed(3)})`;
  ctx.lineWidth = 2.0;
  ctx.beginPath(); ctx.arc(sx, sy, 8 + frac * 22, 0, Math.PI * 2); ctx.stroke();
  ctx.restore();
}

function updateFpsCounter(now) {
  fpsFrameCount++;
  const span = now - fpsWindowStartMs;
  if (span >= 500) {
    const fps = Math.min(240, Math.round((fpsFrameCount * 1000) / span));
    fpsFrameCount = 0;
    fpsWindowStartMs = now;
    if (fps !== lastFpsShown) {
      lastFpsShown = fps;
      const col = fps >= 50 ? '#34d399' : (fps >= 30 ? '#fbbf24' : '#fb7185');
      if (dom.bFps) { dom.bFps.textContent = String(fps); dom.bFps.style.color = col; }
      if (dom.fsFps) { dom.fsFps.textContent = String(fps); dom.fsFps.style.color = col; }
    }
  }
}

function renderLoop() {
  const now = performance.now();
  const dt = Math.min(0.05, Math.max(0.001, (now - lastFrameMs) / 1000));
  lastFrameMs = now;
  updateFpsCounter(now);
  const t = advanceInterpolationWindow(now);
  if (activeTab === 'arena' || isFullscreen) {
    drawArena(now, dt, t);
  }
  requestAnimationFrame(renderLoop);
}

function drawArena(now, dt, t) {
  if (!ctx || (ctx.isContextLost && ctx.isContextLost())) return;
  syncCanvasResolution();

  // Unconditional full-buffer opaque wipe & exact transform restore (immune to Chrome GPU context resets!)
  ctx.setTransform(1, 0, 0, 1, 0, 0);
  ctx.globalCompositeOperation = 'source-over';
  ctx.globalAlpha = 1;
  ctx.setLineDash([]);
  ctx.fillStyle = '#02040a';
  ctx.fillRect(0, 0, canvas.width, canvas.height);
  ctx.setTransform(canvas.width / LOGICAL_W, 0, 0, canvas.height / LOGICAL_H, 0, 0);

  ctx.save();

  // 0. Self-healing cached deep-space void & nebulae
  if (bgCacheDirty) rebuildBackgroundCache();
  if (!bgCacheDirty && bctx && !(bctx.isContextLost && bctx.isContextLost())) {
    ctx.drawImage(bgCache, 0, 0, LOGICAL_W, LOGICAL_H);
  }

  // Decay screen shake smoothly by dt
  if (screenShake > 0.05) {
    const sx = (Math.random() - 0.5) * screenShake;
    const sy = (Math.random() - 0.5) * screenShake;
    ctx.translate(sx, sy);
    screenShake = Math.max(0, screenShake - dt * 26);
  }

  // Slow breathing cosmic nebulae glow (cached gradients + bounded 640x640 fills)
  if (!nebulaGrad1) {
    nebulaGrad1 = ctx.createRadialGradient(280, 340, 10, 280, 340, 320);
    nebulaGrad1.addColorStop(0, 'rgba(56, 189, 248, 1)');
    nebulaGrad1.addColorStop(1, 'rgba(0,0,0,0)');
    nebulaGrad2 = ctx.createRadialGradient(1000, 380, 10, 1000, 380, 320);
    nebulaGrad2.addColorStop(0, 'rgba(244, 63, 94, 1)');
    nebulaGrad2.addColorStop(1, 'rgba(0,0,0,0)');
  }
  ctx.save();
  ctx.globalCompositeOperation = 'lighter';
  const breath = 0.045 + 0.03 * Math.sin(now * 0.00045);
  ctx.globalAlpha = breath;
  ctx.fillStyle = nebulaGrad1;
  ctx.fillRect(280 - 320, 340 - 320, 640, 640);
  ctx.globalAlpha = breath * 0.9;
  ctx.fillStyle = nebulaGrad2;
  ctx.fillRect(1000 - 320, 380 - 320, 640, 640);
  ctx.restore();

  const state = toState;
  const prev = fromState || state;

  // Interpolated player ship center for butter-smooth 3-layer starfield parallax
  let camDx = 0, camDy = 0;
  let playerWorld = null;
  if (state && state.bounds && state.ships && state.ships.length > 0) {
    const s0 = state.ships.find(s => s.fleetIndex === 0) || state.ships[0];
    const p0 = (prev && prev.ships) ? prev.ships.find(s => s.id === s0.id) : null;
    const ix = p0 ? lerp(p0.x, s0.x, t) : s0.x;
    const iy = p0 ? lerp(p0.y, s0.y, t) : s0.y;
    playerWorld = { x: ix, y: iy, active: s0.active };
    const midX = state.bounds.minX + state.bounds.width * 0.5;
    const midY = state.bounds.minY + state.bounds.height * 0.5;
    camDx = ix - midX;
    camDy = iy - midY;
  }

  // 3-layer tinted starfield (fast fillRect for distant layers, crisp arcs + glints for foreground)
  for (let li = 0; li < starLayers.length; li++) {
    const layer = starLayers[li];
    const useRect = li < 2;
    for (let i = 0; i < layer.length; i++) {
      const s = layer[i];
      const px = ((s.x - camDx * s.depth) % LOGICAL_W + LOGICAL_W) % LOGICAL_W;
      const py = ((s.y + camDy * s.depth) % LOGICAL_H + LOGICAL_H) % LOGICAL_H;
      ctx.globalAlpha = 0.24 + 0.58 * (0.5 + 0.5 * Math.sin(now * 0.002 + s.phase));
      ctx.fillStyle = s.color;
      if (useRect) {
        const d = s.r * 2;
        ctx.fillRect(px - s.r, py - s.r, d, d);
      } else {
        ctx.beginPath(); ctx.arc(px, py, s.r, 0, Math.PI * 2); ctx.fill();
        if (s.glint) {
          ctx.strokeStyle = s.color;
          ctx.lineWidth = 0.6;
          ctx.beginPath();
          ctx.moveTo(px - 4.2, py); ctx.lineTo(px + 4.2, py);
          ctx.moveTo(px, py - 4.2); ctx.lineTo(px, py + 4.2);
          ctx.stroke();
        }
      }
    }
  }
  ctx.globalAlpha = 1;

  // Batched tactical micro-grid & crosshairs (2 draw calls total instead of 51)
  ctx.strokeStyle = 'rgba(56, 189, 248, 0.034)';
  ctx.lineWidth = 1;
  ctx.beginPath();
  for (let gx = 80; gx < LOGICAL_W; gx += 80) { ctx.moveTo(gx, 0); ctx.lineTo(gx, LOGICAL_H); }
  for (let gy = 80; gy < LOGICAL_H; gy += 80) { ctx.moveTo(0, gy); ctx.lineTo(LOGICAL_W, gy); }
  ctx.stroke();

  ctx.strokeStyle = 'rgba(56, 189, 248, 0.095)';
  ctx.beginPath();
  for (let gx = 80; gx < LOGICAL_W; gx += 160) {
    for (let gy = 80; gy < LOGICAL_H; gy += 160) {
      ctx.moveTo(gx - 3.5, gy); ctx.lineTo(gx + 3.5, gy);
      ctx.moveTo(gx, gy - 3.5); ctx.lineTo(gx, gy + 3.5);
    }
  }
  ctx.stroke();

  // Crisp laser sector perimeter & tactical corner brackets
  ctx.strokeStyle = 'rgba(56, 189, 248, 0.20)';
  ctx.lineWidth = 1;
  ctx.strokeRect(4.5, 4.5, LOGICAL_W - 9, LOGICAL_H - 9);
  ctx.strokeStyle = 'rgba(56, 189, 248, 0.56)';
  ctx.lineWidth = 2;
  const br = 26;
  ctx.beginPath();
  ctx.moveTo(4.5, 4.5 + br); ctx.lineTo(4.5, 4.5); ctx.lineTo(4.5 + br, 4.5);
  ctx.moveTo(LOGICAL_W - 4.5 - br, 4.5); ctx.lineTo(LOGICAL_W - 4.5, 4.5); ctx.lineTo(LOGICAL_W - 4.5, 4.5 + br);
  ctx.moveTo(4.5, LOGICAL_H - 4.5 - br); ctx.lineTo(4.5, LOGICAL_H - 4.5); ctx.lineTo(4.5 + br, LOGICAL_H - 4.5);
  ctx.moveTo(LOGICAL_W - 4.5 - br, LOGICAL_H - 4.5); ctx.lineTo(LOGICAL_W - 4.5, LOGICAL_H - 4.5); ctx.lineTo(LOGICAL_W - 4.5, LOGICAL_H - 4.5 - br);
  ctx.stroke();

  if (!state || !state.bounds) { ctx.restore(); return; }
  const b = state.bounds;
  const scaleX = LOGICAL_W / Math.max(b.width, 1);
  const scaleY = LOGICAL_H / Math.max(b.height, 1);
  const entityScale = Math.min(1, 144 / Math.max(b.width, 1));

  ctx.fillStyle = 'rgba(148, 163, 184, 0.34)';
  ctx.font = '10px Consolas, monospace';
  ctx.fillText(`SEC-01 // ${Math.round(b.width)}×${Math.round(b.height)} // 60 FPS`, 14, LOGICAL_H - 12);

  // Amber border proximity warning when human ship nears arena wall (< 10 u)
  if (playerWorld && playerWorld.active && state.humanMode) {
    const warnDist = 10.0;
    const dLeft = playerWorld.x - b.minX;
    const dRight = (b.minX + b.width) - playerWorld.x;
    const dBottom = playerWorld.y - b.minY;
    const dTop = (b.minY + b.height) - playerWorld.y;
    const drawEdgeWarn = (dist, x0, y0, x1, y1, rx, ry, rw, rh) => {
      if (dist >= warnDist) return;
      const alpha = Math.max(0, (1 - dist / warnDist) * 0.36);
      const g = ctx.createLinearGradient(x0, y0, x1, y1);
      g.addColorStop(0, `rgba(251, 191, 36, ${alpha.toFixed(3)})`);
      g.addColorStop(1, 'rgba(251, 191, 36, 0)');
      ctx.fillStyle = g;
      ctx.fillRect(rx, ry, rw, rh);
    };
    drawEdgeWarn(dLeft, 0, 0, 38, 0, 0, 0, 38, LOGICAL_H);
    drawEdgeWarn(dRight, LOGICAL_W, 0, LOGICAL_W - 38, 0, LOGICAL_W - 38, 0, 38, LOGICAL_H);
    drawEdgeWarn(dTop, 0, 0, 0, 38, 0, 0, LOGICAL_W, 38);
    drawEdgeWarn(dBottom, 0, LOGICAL_H, 0, LOGICAL_H - 38, 0, LOGICAL_H - 38, LOGICAL_W, 38);
  }

  // Precompute interpolated ship screen positions & update dual ribbon trails
  const tAng = Math.min(1, t);
  const prevShipMap = new Map((prev.ships || []).map(s => [s.id, s]));
  const shipInterpMap = new Map();
  const aliveShipIds = new Set();
  for (const sh of (state.ships || [])) {
    const psh = prevShipMap.get(sh.id);
    const ix = psh ? lerp(psh.x, sh.x, t) : sh.x;
    const iy = psh ? lerp(psh.y, sh.y, t) : sh.y;
    const iAng = psh ? lerpAngle(psh.angleRad, sh.angleRad, tAng) : sh.angleRad;
    const [sx, sy] = toScreen(b, ix, iy);
    const moved = !!(psh && Math.hypot(sh.x - psh.x, sh.y - psh.y) > 0.04);
    shipInterpMap.set(sh.id, { sh, psh, sx, sy, iAng, moved });

    if (sh.active) {
      aliveShipIds.add(sh.id);
      let tr = shipTrails.get(sh.id);
      if (!tr) { tr = { fleetIndex: sh.fleetIndex, pts: [] }; shipTrails.set(sh.id, tr); }
      const backX = sx - Math.cos(-iAng) * 14.5;
      const backY = sy - Math.sin(-iAng) * 14.5;
      const latX = -Math.sin(-iAng);
      const latY = Math.cos(-iAng);
      const last = tr.pts[tr.pts.length - 1];
      if (!last || Math.hypot(backX - last.x, backY - last.y) > 2.0 || now - last.t > 24) {
        tr.pts.push({ x: backX, y: backY, latX, latY, moved, t: now });
        if (tr.pts.length > 14) tr.pts.shift();
      }
      while (tr.pts.length > 0 && now - tr.pts[0].t > 360) tr.pts.shift();
    } else {
      shipTrails.delete(sh.id);
    }
  }
  for (const id of shipTrails.keys()) { if (!aliveShipIds.has(id)) shipTrails.delete(id); }

  // 1. Orbital Refueler Tankers & Faction-Colored Energy Transfer Beams
  const prevRefMap = new Map((prev.refuelers || []).map(r => [r.id, r]));
  const linkByRefueler = new Map((state.refuelLinks || []).map(l => [l.refuelerId, l]));
  const refScreenMap = new Map();

  for (const r of (state.refuelers || [])) {
    const pr = prevRefMap.get(r.id);
    const rxW = pr ? lerp(pr.x, r.x, t) : r.x;
    const ryW = pr ? lerp(pr.y, r.y, t) : r.y;
    const [rx, ry] = toScreen(b, rxW, ryW);
    const isFriendly = r.fleetIndex === 0;
    const activeDock = r.state === 'Transferring' || r.state === 'Docking';
    const moved = !!(pr && Math.hypot(r.x - pr.x, r.y - pr.y) > 0.04);

    // Smooth tanker heading aligned to flight vector or docked target
    let targetAng = refuelerHeadings.has(r.id) ? refuelerHeadings.get(r.id) : (isFriendly ? 0 : Math.PI);
    const activeLink = linkByRefueler.get(r.id);
    if (activeLink) {
      const targetShip = shipInterpMap.get(activeLink.shipId);
      const [tx, ty] = targetShip ? [targetShip.sx, targetShip.sy] : toScreen(b, activeLink.toX, activeLink.toY);
      targetAng = Math.atan2(-(ty - ry), tx - rx);
    } else if (moved) {
      targetAng = Math.atan2(r.y - pr.y, r.x - pr.x);
    }
    const prevAng = refuelerHeadings.has(r.id) ? refuelerHeadings.get(r.id) : targetAng;
    const refAng = lerpAngle(prevAng, targetAng, Math.min(1, dt * 8.5));
    refuelerHeadings.set(r.id, refAng);
    refScreenMap.set(r.id, { rx, ry, refAng, isFriendly });

    // Rotating 4-arc tactical docking field in faction color
    const dockPx = (r.dockingRadius || 13) * scaleX;
    const ringSpin = now * 0.00038 * (isFriendly ? 1 : -1);
    const ringAlpha = activeDock ? 0.48 : 0.17;
    ctx.strokeStyle = isFriendly
      ? `rgba(45, 212, 191, ${ringAlpha})`
      : `rgba(249, 115, 22, ${ringAlpha})`;
    ctx.lineWidth = activeDock ? 1.7 : 1.2;
    for (let k = 0; k < 4; k++) {
      const a0 = ringSpin + k * (Math.PI / 2) + 0.18;
      const a1 = a0 + 1.15;
      ctx.beginPath(); ctx.arc(rx, ry, dockPx, a0, a1); ctx.stroke();
    }

    ctx.save();
    ctx.translate(rx, ry);
    ctx.scale(entityScale, entityScale);
    drawRefuelerTanker(now, r, refAng, moved);
    ctx.restore();
  }

  // Faction-colored refueling energy tether with 6 animated traveling energy beads
  for (const link of (state.refuelLinks || [])) {
    const refInfo = link.refuelerId ? refScreenMap.get(link.refuelerId) : null;
    const shipPos = link.shipId ? shipInterpMap.get(link.shipId) : null;
    const isFriendly = (link.fleetIndex !== undefined) ? (link.fleetIndex === 0) : (refInfo ? refInfo.isFriendly : true);
    let fx, fy;
    if (refInfo) {
      fx = refInfo.rx + Math.cos(-refInfo.refAng) * (19.5 * entityScale);
      fy = refInfo.ry + Math.sin(-refInfo.refAng) * (19.5 * entityScale);
    } else {
      [fx, fy] = toScreen(b, link.fromX, link.fromY);
    }
    const [tx, ty] = shipPos ? [shipPos.sx, shipPos.sy] : toScreen(b, link.toX, link.toY);

    ctx.save();
    ctx.globalCompositeOperation = 'lighter';
    ctx.lineCap = 'round';
    ctx.strokeStyle = isFriendly ? 'rgba(45, 212, 191, 0.24)' : 'rgba(249, 115, 22, 0.24)';
    ctx.lineWidth = 7.5 + Math.sin(now * 0.02) * 1.4;
    ctx.beginPath(); ctx.moveTo(fx, fy); ctx.lineTo(tx, ty); ctx.stroke();

    ctx.strokeStyle = isFriendly ? 'rgba(94, 234, 212, 0.85)' : 'rgba(251, 191, 36, 0.85)';
    ctx.lineWidth = 1.9;
    ctx.beginPath(); ctx.moveTo(fx, fy); ctx.lineTo(tx, ty); ctx.stroke();

    const beadSprite = isFriendly ? ensureSpriteCache().glowTeal : ensureSpriteCache().glowAmber;
    for (let k = 0; k < 6; k++) {
      const u = ((k / 6) + now * 0.0014) % 1;
      const bx = lerp(fx, tx, u);
      const by = lerp(fy, ty, u);
      ctx.drawImage(beadSprite, bx - 6.5, by - 6.5, 13, 13);
    }
    ctx.restore();
  }

  // 2. Realistic 3D-Lit Procedural Cratered & Volcanic Asteroids
  const prevMetMap = new Map((prev.meteorites || []).map(m => [m.id, m]));
  const activeMetIds = new Set();
  const wakeScale = (100 / Math.max(20, state.tickMs || 50)) * 1.15;
  for (const m of (state.meteorites || [])) {
    activeMetIds.add(m.id);
    const pm = prevMetMap.get(m.id);
    const startX = pm ? pm.x : (m.x - m.vx);
    const startY = pm ? pm.y : (m.y - m.vy);
    const [mx, my] = toScreen(b, lerp(startX, m.x, t), lerp(startY, m.y, t));
    const mr = Math.max(11, m.radius * scaleX * 0.78);
    const tailDx = m.vx * scaleX * wakeScale;
    const tailDy = -m.vy * scaleY * wakeScale;
    drawAsteroid(now, dt, m, mx, my, mr, tailDx, tailDy);
  }
  for (const id of asteroidCache.keys()) { if (!activeMetIds.has(id)) asteroidCache.delete(id); }

  // 3. Dual Plasma Ribbon Ship Trails (rendered beneath hulls)
  drawShipRibbonTrails(now);

  // 4. Active & Impact-Finishing Plasma Torpedoes + Muzzle Flashes
  const prevMsMap = new Map((prev.missiles || []).map(ms => [ms.id, ms]));
  const activeMsIds = new Set();
  for (const ms of (state.missiles || [])) {
    activeMsIds.add(ms.id);
    const pms = prevMsMap.get(ms.id);
    const startX = pms ? pms.x : (ms.x - ms.vx);
    const startY = pms ? pms.y : (ms.y - ms.vy);
    const [px, py] = toScreen(b, lerp(startX, ms.x, t), lerp(startY, ms.y, t));

    let pts = missileTrails.get(ms.id);
    if (!pts) { pts = []; missileTrails.set(ms.id, pts); }
    const last = pts[pts.length - 1];
    if (!last || Math.hypot(px - last.x, py - last.y) > 2.2) {
      pts.push({ x: px, y: py });
      if (pts.length > 10) pts.shift();
    }
    drawTorpedo(px, py, ms.vx, ms.vy, ms.fleetIndex, pts, ms.weaponType);
  }
  for (const id of missileTrails.keys()) { if (!activeMsIds.has(id)) missileTrails.delete(id); }

  for (let i = dyingMissiles.length - 1; i >= 0; i--) {
    const dm = dyingMissiles[i];
    dm.age += dt;
    const u = Math.min(1, dm.age / dm.duration);
    const [px, py] = toScreen(b, lerp(dm.startX, dm.endX, u), lerp(dm.startY, dm.endY, u));
    dm.trail.push({ x: px, y: py });
    if (dm.trail.length > 10) dm.trail.shift();
    drawTorpedo(px, py, dm.vx, dm.vy, dm.fleetIndex, dm.trail, dm.weaponType);
    if (dm.age >= dm.duration) dyingMissiles.splice(i, 1);
  }

  const spFx = ensureSpriteCache();
  for (let i = muzzleFlashes.length - 1; i >= 0; i--) {
    const mf = muzzleFlashes[i];
    mf.age += dt;
    if (mf.age >= mf.duration) { muzzleFlashes.splice(i, 1); continue; }
    const u = 1 - mf.age / mf.duration;
    const r = 16 * u + 4;
    ctx.save();
    ctx.globalCompositeOperation = 'lighter';
    ctx.globalAlpha = u;
    ctx.drawImage(mf.fleetIndex === 0 ? spFx.glowCyan : spFx.glowRose, mf.x - r, mf.y - r, r * 2, r * 2);
    ctx.restore();
  }

  // 5. Starfighters (Vanguard Mk.IV vs Crimson Talon + Tactical HUD Reticle + Warnings)
  for (const { sh, sx, sy, iAng, moved } of shipInterpMap.values()) {
    if (!sh.active) {
      ctx.strokeStyle = 'rgba(239, 68, 68, 0.52)';
      ctx.lineWidth = 2;
      ctx.beginPath();
      ctx.moveTo(sx - 10, sy - 10); ctx.lineTo(sx + 10, sy + 10);
      ctx.moveTo(sx + 10, sy - 10); ctx.lineTo(sx - 10, sy + 10);
      ctx.stroke();
      continue;
    }

    const isFriendly = sh.fleetIndex === 0;
    const labelColor = isFriendly ? '#7dd3fc' : '#fda4af';

    // Critical hull short-circuit sparks
    if (sh.shield <= 0 && sh.hull / Math.max(sh.maxHull, 1) <= 0.45 && Math.random() < dt * 8) {
      const a = Math.random() * Math.PI * 2;
      particles.push({
        x: sx + (Math.random() - 0.5) * 14, y: sy + (Math.random() - 0.5) * 14,
        vx: Math.cos(a) * 55, vy: Math.sin(a) * 55,
        life: 0.25, maxLife: 0.25, size: 1.5, streak: true, color: '#fde047',
      });
    }

    // Subtle shield dome arc proportional to shield %
    if (sh.shield > 0) {
      const shFrac = sh.shield / Math.max(sh.maxShield, 1);
      const pulse = (26 + Math.sin(now * 0.0065) * 0.9) * entityScale;
      ctx.strokeStyle = isFriendly ? 'rgba(56, 189, 248, 0.44)' : 'rgba(251, 113, 133, 0.40)';
      ctx.lineWidth = 1.6;
      ctx.beginPath();
      ctx.arc(sx, sy, pulse, -Math.PI / 2, -Math.PI / 2 + Math.PI * 2 * shFrac);
      ctx.stroke();
    }

    // Weapon cooldown ring & low-fuel warning arc for player
    const cdMax = Math.max(1, state.cooldownMax || 5);
    const readyFrac = 1 - Math.min(1, (state.cooldownRemaining || 0) / cdMax);
    if (isFriendly && state.humanMode) {
      ctx.strokeStyle = readyFrac >= 1 ? 'rgba(52, 211, 153, 0.62)' : 'rgba(251, 191, 36, 0.52)';
      ctx.lineWidth = 1.4;
      ctx.beginPath();
      ctx.arc(sx, sy, 31 * entityScale, Math.PI * 0.72, Math.PI * 0.72 + Math.PI * 1.56 * readyFrac);
      ctx.stroke();
    }

    const lowFuel = sh.fuelCap > 0 && (sh.fuel / sh.fuelCap) <= 0.30;
    if (lowFuel && isFriendly && state.humanMode) {
      const fa = 0.45 + 0.45 * Math.sin(now * 0.012);
      ctx.strokeStyle = `rgba(251, 191, 36, ${fa.toFixed(2)})`;
      ctx.lineWidth = 1.4;
      ctx.setLineDash([4, 4]);
      ctx.beginPath(); ctx.arc(sx, sy, 35 * entityScale, 0, Math.PI * 2); ctx.stroke();
      ctx.setLineDash([]);
    }

    // Fog of War (Flow 3.12): radar sensor perimeter around friendly fleet
    if (state.fogOfWar && state.visionRadius > 0 && isFriendly) {
      const vrPx = state.visionRadius * scaleX;
      ctx.save();
      ctx.strokeStyle = 'rgba(45, 212, 191, 0.30)';
      ctx.lineWidth = 1.4;
      ctx.setLineDash([8, 6]);
      ctx.beginPath(); ctx.arc(sx, sy, vrPx, 0, Math.PI * 2); ctx.stroke();
      ctx.setLineDash([]);
      const sweepAng = (now * 0.0018) % (Math.PI * 2);
      ctx.strokeStyle = 'rgba(45, 212, 191, 0.18)';
      ctx.lineWidth = 2.0;
      ctx.beginPath(); ctx.moveTo(sx, sy); ctx.lineTo(sx + Math.cos(sweepAng) * vrPx, sy + Math.sin(sweepAng) * vrPx); ctx.stroke();
      ctx.restore();
    }

    ctx.save();
    ctx.translate(sx, sy);
    ctx.rotate(-iAng);
    ctx.scale(entityScale, entityScale);

    // Calibrated tactical laser aiming reticle for human pilot
    if (isFriendly && state.humanMode) {
      const aimGrad = ctx.createLinearGradient(28, 0, 280, 0);
      aimGrad.addColorStop(0, readyFrac >= 1 ? 'rgba(56, 189, 248, 0.48)' : 'rgba(251, 191, 36, 0.36)');
      aimGrad.addColorStop(1, 'rgba(56, 189, 248, 0)');
      ctx.strokeStyle = aimGrad;
      ctx.lineWidth = 1.25;
      ctx.setLineDash([7, 7]);
      ctx.beginPath(); ctx.moveTo(28, 0); ctx.lineTo(280, 0); ctx.stroke();
      ctx.setLineDash([]);

      ctx.strokeStyle = readyFrac >= 1 ? 'rgba(52, 211, 153, 0.58)' : 'rgba(251, 191, 36, 0.48)';
      ctx.lineWidth = 1.1;
      for (const rx of [88, 158, 228]) {
        ctx.beginPath(); ctx.moveTo(rx, -4); ctx.lineTo(rx, 4); ctx.stroke();
      }
      ctx.beginPath();
      ctx.moveTo(153, -6); ctx.lineTo(158, 0); ctx.lineTo(153, 6);
      ctx.stroke();
    }

    drawShipHull(now, moved, isFriendly, sh.shipClass);
    ctx.restore();

    // Compact tactical callsign & micro hull/shield bar
    ctx.font = 'bold 10.5px "Segoe UI", sans-serif';
    ctx.fillStyle = labelColor;
    ctx.textAlign = 'center';
    ctx.fillText(sh.player, sx, sy - Math.round(35 * entityScale) - 4);
    if (lowFuel && isFriendly && state.humanMode) {
      ctx.font = 'bold 9px Consolas, monospace';
      ctx.fillStyle = '#fbbf24';
      ctx.fillText('LOW FUEL', sx, sy + Math.round(43 * entityScale) + 3);
    }
    ctx.textAlign = 'left';
  }

  // 6. Hexagonal Shield Hit Ripples (locked onto moving ships)
  for (let i = shieldRipples.length - 1; i >= 0; i--) {
    const sr = shieldRipples[i];
    sr.age += dt;
    if (sr.age >= sr.duration) { shieldRipples.splice(i, 1); continue; }
    const target = shipInterpMap.get(sr.shipId);
    if (target && target.sh.active) {
      drawHexShieldRipple(target.sx, target.sy, sr.fleetIndex, sr.age / sr.duration);
    }
  }

  // 7. Directional Streak Sparks, Spinning Hull Debris, Multi-Layer Explosions & Floating Damage
  for (let i = particles.length - 1; i >= 0; i--) {
    const pt = particles[i];
    pt.life -= dt;
    if (pt.life <= 0) { particles.splice(i, 1); continue; }
    const drag = Math.max(0, 1 - dt * 2.8);
    pt.vx *= drag;
    pt.vy *= drag;
    pt.x += pt.vx * dt;
    pt.y += pt.vy * dt;
    const a = Math.max(0, pt.life / pt.maxLife);
    ctx.globalAlpha = a;
    if (pt.streak) {
      ctx.strokeStyle = pt.color;
      ctx.lineWidth = pt.size;
      ctx.lineCap = 'round';
      ctx.beginPath();
      ctx.moveTo(pt.x, pt.y);
      ctx.lineTo(pt.x - pt.vx * 0.036, pt.y - pt.vy * 0.036);
      ctx.stroke();
    } else {
      ctx.fillStyle = pt.color;
      ctx.beginPath(); ctx.arc(pt.x, pt.y, pt.size, 0, Math.PI * 2); ctx.fill();
    }
  }
  ctx.globalAlpha = 1;

  for (let i = debrisShards.length - 1; i >= 0; i--) {
    const d = debrisShards[i];
    d.life -= dt;
    if (d.life <= 0) { debrisShards.splice(i, 1); continue; }
    d.x += d.vx * dt; d.y += d.vy * dt; d.rot += d.vrot * dt;
    d.vx *= Math.max(0, 1 - dt * 1.4); d.vy *= Math.max(0, 1 - dt * 1.4);
    const a = Math.max(0, d.life / d.maxLife);
    ctx.save();
    ctx.translate(d.x, d.y);
    ctx.rotate(d.rot);
    ctx.globalAlpha = a;
    ctx.fillStyle = a > 0.65 ? '#fb923c' : d.color;
    ctx.strokeStyle = '#e2e8f0';
    ctx.lineWidth = 0.7;
    ctx.beginPath();
    ctx.moveTo(d.size, 0);
    ctx.lineTo(-d.size * 0.7, -d.size * 0.6);
    ctx.lineTo(-d.size * 0.4, d.size * 0.75);
    ctx.closePath();
    ctx.fill();
    ctx.stroke();
    ctx.restore();
  }
  ctx.globalAlpha = 1;

  for (let i = explosions.length - 1; i >= 0; i--) {
    const ex = explosions[i];
    ex.r += (ex.maxR - ex.r) * Math.min(1, dt * 8.5);
    ex.ring2R += (ex.ring2MaxR - ex.ring2R) * Math.min(1, dt * 6.0);
    ex.alpha -= dt * 2.0;
    ex.coreAlpha = Math.max(0, ex.coreAlpha - dt * 6.5);
    if (ex.alpha <= 0) { explosions.splice(i, 1); continue; }

    ctx.save();
    ctx.globalCompositeOperation = 'lighter';
    if (ex.coreAlpha > 0.02) {
      const cr = ex.maxR * 0.55;
      ctx.globalAlpha = ex.coreAlpha;
      ctx.drawImage(spFx.glowExplode, ex.x - cr, ex.y - cr, cr * 2, cr * 2);
    }
    ctx.strokeStyle = ex.color;
    ctx.globalAlpha = ex.alpha;
    ctx.lineWidth = 2.8;
    ctx.beginPath(); ctx.arc(ex.x, ex.y, ex.r, 0, Math.PI * 2); ctx.stroke();

    ctx.strokeStyle = '#fef08a';
    ctx.globalAlpha = ex.alpha * 0.65;
    ctx.lineWidth = 1.2;
    ctx.beginPath(); ctx.arc(ex.x, ex.y, ex.ring2R, 0, Math.PI * 2); ctx.stroke();
    ctx.restore();
  }

  for (let i = floatTexts.length - 1; i >= 0; i--) {
    const ft = floatTexts[i];
    ft.y += ft.vy * dt; ft.alpha -= dt * 1.45;
    if (ft.alpha <= 0) { floatTexts.splice(i, 1); continue; }
    ctx.fillStyle = ft.color;
    ctx.globalAlpha = ft.alpha;
    ctx.font = 'bold 15px "Segoe UI", sans-serif';
    ctx.textAlign = 'center';
    ctx.fillText(ft.text, ft.x, ft.y);
    ctx.textAlign = 'left';
  }
  ctx.globalAlpha = 1;

  // 8. Cinematic Thread Migration Warp-Wave & Toast
  if (migrationPulse > 0.01) {
    const waveX = (1 - migrationPulse) * LOGICAL_W;
    ctx.save();
    ctx.globalCompositeOperation = 'lighter';
    const wg = ctx.createLinearGradient(waveX - 120, 0, waveX + 20, 0);
    wg.addColorStop(0, 'rgba(167, 139, 250, 0)');
    wg.addColorStop(0.7, `rgba(124, 58, 237, ${(migrationPulse * 0.28).toFixed(3)})`);
    wg.addColorStop(0.95, `rgba(56, 189, 248, ${(migrationPulse * 0.42).toFixed(3)})`);
    wg.addColorStop(1, 'rgba(233, 213, 255, 0)');
    ctx.fillStyle = wg;
    ctx.fillRect(waveX - 120, 0, 140, LOGICAL_H);

    ctx.strokeStyle = `rgba(233, 213, 255, ${(migrationPulse * 0.85).toFixed(2)})`;
    ctx.lineWidth = 2;
    ctx.beginPath(); ctx.moveTo(waveX, 0); ctx.lineTo(waveX, LOGICAL_H); ctx.stroke();
    ctx.restore();
    migrationPulse = Math.max(0, migrationPulse - dt * 1.35);
  }

  if (migrationToast.timer > 0) {
    migrationToast.timer = Math.max(0, migrationToast.timer - dt);
    const ta = Math.min(1, migrationToast.timer * 2.2);
    ctx.save();
    ctx.globalAlpha = ta;
    ctx.fillStyle = 'rgba(15, 10, 36, 0.78)';
    ctx.strokeStyle = 'rgba(167, 139, 250, 0.65)';
    ctx.lineWidth = 1.2;
    ctx.beginPath(); ctx.roundRect(LOGICAL_W / 2 - 190, 18, 380, 30, 8); ctx.fill(); ctx.stroke();
    ctx.fillStyle = '#e9d5ff';
    ctx.font = 'bold 12px Consolas, monospace';
    ctx.textAlign = 'center';
    ctx.fillText(migrationToast.text, LOGICAL_W / 2, 37);
    ctx.restore();
  }

  // Dim fullscreen bottom hint smoothly while actively dogfighting (only touch DOM on state transition)
  if (isFullscreen && dom.fsHint) {
    const shouldDim = !state.waitingStart && state.status === 'Running' && now > bannerBrightUntilMs;
    if (shouldDim !== fsHintDimmed) {
      fsHintDimmed = shouldDim;
      dom.fsHint.classList.toggle('dimmed', shouldDim);
    }
  }

  // 9. Accurate Victory / Defeat / Draw Overlay
  if (state.status !== 'Running') {
    ctx.fillStyle = 'rgba(2, 5, 11, 0.74)';
    ctx.fillRect(0, 0, LOGICAL_W, LOGICAL_H);
    ctx.textAlign = 'center';
    let title = 'НИЧЬЯ!';
    let color = '#fbbf24';
    if (state.outcome === 'Victory') {
      const playerWon = state.winnerFleetIndex === 0;
      title = state.humanMode
        ? (playerWon ? 'ПОБЕДА!' : 'ПОРАЖЕНИЕ!')
        : `ПОБЕДА: ${state.winner || ''}`;
      color = playerWon ? '#34d399' : '#fb7185';
    }
    ctx.fillStyle = color; ctx.font = 'bold 46px "Segoe UI", sans-serif';
    ctx.fillText(title, LOGICAL_W / 2, LOGICAL_H / 2 - 16);
    ctx.fillStyle = '#e2e8f0'; ctx.font = '16px "Segoe UI", sans-serif';
    ctx.fillText('Нажми [R / К] или кнопку «Рестарт», чтобы начать новый бой', LOGICAL_W / 2, LOGICAL_H / 2 + 26);
    ctx.textAlign = 'left';
  }

  ctx.restore();
}

function createBarHandle(label, color) {
  const row = document.createElement('div');
  row.className = 'bar-wrap';
  const lbl = document.createElement('span'); lbl.textContent = label;
  const bar = document.createElement('div'); bar.className = 'bar';
  const fill = document.createElement('div'); fill.className = 'fill';
  fill.style.background = color;
  bar.appendChild(fill);
  const val = document.createElement('span');
  row.append(lbl, bar, val);
  return { row, fill, val, lastPct: -1, lastText: '' };
}

function updateBarHandle(handle, current, max) {
  const pct = max > 0 ? Math.round((current / max) * 100) : 0;
  if (pct !== handle.lastPct) {
    handle.lastPct = pct;
    handle.fill.style.width = `${pct}%`;
  }
  const text = `${current}/${max}`;
  if (text !== handle.lastText) {
    handle.lastText = text;
    handle.val.textContent = text;
  }
}

function renderShipCardsInto(container, ships, compact) {
  const slot = compact ? shipCardCache.compact : shipCardCache.normal;
  const key = ships.map(s => `${s.id}:${s.fleetIndex}:${s.player}:${s.shipClass}:${s.fuelCap > 0 ? 1 : 0}:${s.ammoCap > 0 ? 1 : 0}`).join('|');
  if (slot.key !== key) {
    container.replaceChildren();
    slot.cards = [];
    slot.key = key;
    for (const sh of ships) {
      const card = document.createElement('div');
      card.className = compact ? 'fs-pill fs-ship-card' : 'ship-row';
      const head = document.createElement('div'); head.className = 'ship-head';
      const nameEl = document.createElement('span');
      nameEl.style.color = sh.fleetIndex === 0 ? '#38bdf8' : '#fb7185';
      nameEl.textContent = compact ? sh.player : `${sh.player} (${sh.shipClass})`;
      const stEl = document.createElement('span');
      head.append(nameEl, stEl);
      card.appendChild(head);

      const shieldBar = createBarHandle('Щит', '#38bdf8');
      const hullBar = createBarHandle(compact ? 'Брн' : 'Броня', '#34d399');
      card.append(shieldBar.row, hullBar.row);

      let fuelBar = null;
      let ammoBar = null;
      if (sh.fuelCap > 0) {
        fuelBar = createBarHandle(compact ? 'Топ' : 'Топл.', '#fbbf24');
        card.appendChild(fuelBar.row);
      }
      if (sh.ammoCap > 0) {
        ammoBar = createBarHandle(compact ? 'Рак' : 'Ракеты', '#a78bfa');
        card.appendChild(ammoBar.row);
      }

      container.appendChild(card);
      slot.cards.push({ stEl, lastActive: null, shieldBar, hullBar, fuelBar, ammoBar });
    }
  }

  for (let i = 0; i < ships.length; i++) {
    const sh = ships[i];
    const h = slot.cards[i];
    if (!h) continue;
    if (h.lastActive !== sh.active) {
      h.lastActive = sh.active;
      h.stEl.textContent = sh.active ? (compact ? 'OK' : 'В СТРОЮ') : 'СБИТ';
      h.stEl.style.color = sh.active ? '#34d399' : '#f87171';
    }
    updateBarHandle(h.shieldBar, sh.shield, sh.maxShield);
    updateBarHandle(h.hullBar, sh.hull, sh.maxHull);
    if (h.fuelBar) {
      updateBarHandle(h.fuelBar, sh.fuel, sh.fuelCap);
    }
    if (h.ammoBar) {
      updateBarHandle(h.ammoBar, sh.ammo, sh.ammoCap);
    }
  }
}

function updateHud(state) {
  currentHuman = state.humanMode;
  currentRules = state.rulesEnabled;
  const tickStr = `${state.tick}/${state.maxTicks}`;
  if (isFullscreen) {
    dom.fsTick.textContent = tickStr;
    dom.fsWorker.textContent = state.workerId;
    dom.fsThread.textContent = state.threadId;
    dom.fsGen.textContent = state.generation;
    dom.fsBtnPause.textContent = state.paused ? '▶' : '⏸';
    dom.fsBtnMode.textContent = state.humanMode ? 'Ты/ИИ' : '2×2';
  } else {
    dom.bTick.textContent = tickStr;
    if (dom.bSrv) dom.bSrv.textContent = String(state.serverInstance || 1);
    dom.bWorker.textContent = state.workerId;
    dom.bThread.textContent = state.threadId;
    dom.bGen.textContent = state.generation;
    dom.bStatus.textContent = state.status;
    dom.btnPause.textContent = state.paused ? 'Продолжить (P)' : 'Пауза (P)';
    dom.btnMode.textContent = state.humanMode ? 'Режим: Ты vs ИИ' : 'Режим: Демо 2×2';
    dom.btnRules.textContent = state.rulesEnabled ? 'RuleBus: ON' : 'RuleBus: OFF';
    dom.btnRules.classList.toggle('rules-on', !!state.rulesEnabled);
    dom.btnRules.classList.toggle('rules-off', !state.rulesEnabled);
    if (state.sessionId && state.sessionId !== lastSyncedConfigSessionId) {
      lastSyncedConfigSessionId = state.sessionId;
      const setVal = (id, v) => { const el = document.getElementById(id); if (el && v != null) el.value = v; };
      const setChk = (id, v) => { const el = document.getElementById(id); if (el) el.checked = !!v; };
      setVal('cfg-ship-class', state.playerShipClass || 'starfighter');
      setVal('cfg-enemy-ai', state.enemyAi || 'ace');
      setVal('cfg-format', state.twoVsTwo ? '2v2' : '1v1');
      setChk('cfg-fog', state.fogOfWar);
      setChk('cfg-piercing', state.armorPiercing);
      setChk('cfg-rot-fuel', state.rotateCostsFuel);
      const pl = state.plugins || {};
      const on = !!state.rulesEnabled;
      setChk('cfg-p-fuel', on && pl.fuel);
      setChk('cfg-p-ammo', on && pl.ammo);
      setChk('cfg-p-meteor', on && pl.meteorites);
      setChk('cfg-p-refuel', on && pl.refueler);
    }
    if (dom.btnPublishArena) {
      dom.btnPublishArena.disabled = !state.hasCompletedArenaEvent;
      dom.btnPublishArena.textContent = state.arenaMatchPublished ? '✓ В Турнире (Дубль?)' : '🏆 В Турнир';
    }
    const wpn = state.activeWeapon || 'rapid-plasma';
    const wMap = { 'rapid-plasma': 'btn-wpn-plasma', 'rt-laser': 'btn-wpn-laser', 'rt-torpedo': 'btn-wpn-torpedo' };
    for (const [k, btnId] of Object.entries(wMap)) {
      const wb = document.getElementById(btnId);
      if (wb) wb.classList.toggle('active', k === wpn);
    }
    renderWorkerChips(state);
  }

  const bannerText = state.banner || '';
  if (bannerText !== lastBannerText) {
    lastBannerText = bannerText;
    dom.banner.textContent = bannerText;
    bannerBrightUntilMs = performance.now() + 2400;
    if (dom.fsHint) {
      dom.fsHint.textContent = bannerText || 'W/Ц – газ · A/Ф, D/В – вираж · Space/А – торпеды · M/Ь – поток · V/М – выход';
      fsHintDimmed = false;
      dom.fsHint.classList.remove('dimmed');
    }
  }

  if (lastHudTick === state.tick) return;
  lastHudTick = state.tick;

  const ships = state.ships || [];
  if (isFullscreen) {
    renderShipCardsInto(dom.fsShipsPanel, ships, true);
  } else {
    renderShipCardsInto(dom.shipsPanel, ships, false);
    const plugins = state.activePlugins || [];
    if (dom.logsTitle) {
      dom.logsTitle.textContent = state.rulesEnabled
        ? `Журнал плагинов (RuleBus: ON · ${plugins.length})`
        : 'Журнал плагинов (RuleBus: OFF)';
    }
    dom.logsPanel.classList.toggle('disabled', !state.rulesEnabled);
    let logsText;
    if (!state.rulesEnabled) {
      logsText = 'RuleBus отключён (чистый BattleCore / NoOpPipeline).\nПлагины топлива, боекомплекта, метеоритов и заправщиков не активны.';
    } else {
      const logs = state.ruleLogs || [];
      const header = plugins.length > 0
        ? `Подключено плагинов (${plugins.length}):\n${plugins.map(p => '• ' + p).join('\n')}`
        : 'RuleBus активен.';
      const body = logs.length > 0
        ? logs.join('\n')
        : 'Ожидание старта полёта (нажми W/A/D/Space)...';
      logsText = `${header}\n---\n${body}`;
    }
    if (logsText !== lastLogsText) {
      lastLogsText = logsText;
      dom.logsPanel.textContent = logsText;
    }
  }
}

function setFullscreenState(active) {
  isFullscreen = active;
  document.body.classList.toggle('is-fullscreen', active);
  if (dom.btnFs) dom.btnFs.textContent = active ? '✕ Свернуть (V/М)' : '⛶ Полный экран (V/М)';
  if (active && (heldButtons.thrust || heldButtons.left || heldButtons.right || heldButtons.fire)) {
    heldButtons.thrust = heldButtons.left = heldButtons.right = heldButtons.fire = false;
    void syncPilotIntent(false);
  }
  syncCanvasResolution();
  const latestState = stateQueue.length > 0 ? stateQueue[stateQueue.length - 1] : toState;
  if (latestState) {
    lastHudTick = -1;
    updateHud(latestState);
  }
}

function toggleFullscreen(btn) {
  if (btn) btn.blur();
  if (!isFullscreen) {
    setFullscreenState(true);
    if (document.documentElement.requestFullscreen) {
      document.documentElement.requestFullscreen()
        .then(() => {
          if (!isFullscreen && document.fullscreenElement && document.exitFullscreen) {
            nativeFullscreen = false;
            document.exitFullscreen().catch(() => {});
          } else {
            nativeFullscreen = true;
          }
        })
        .catch(() => { nativeFullscreen = false; });
    }
  } else {
    setFullscreenState(false);
    nativeFullscreen = false;
    if (document.fullscreenElement && document.exitFullscreen) {
      document.exitFullscreen().catch(() => {});
    }
  }
}

document.addEventListener('fullscreenchange', () => {
  if (document.fullscreenElement) {
    nativeFullscreen = true;
    if (!isFullscreen) setFullscreenState(true);
  } else if (nativeFullscreen) {
    nativeFullscreen = false;
    if (isFullscreen) setFullscreenState(false);
  }
});

function computeIntentQuery() {
  const thrust = heldButtons.thrust || heldKeys.has('KeyW') || heldKeys.has('ArrowUp');
  const left = heldButtons.left || heldKeys.has('KeyA') || heldKeys.has('ArrowLeft');
  const right = heldButtons.right || heldKeys.has('KeyD') || heldKeys.has('ArrowRight');
  const fire = heldButtons.fire || heldKeys.has('Space') || heldKeys.has('KeyF');
  return `thrust=${thrust ? 1 : 0}&left=${left ? 1 : 0}&right=${right ? 1 : 0}&fire=${fire ? 1 : 0}`;
}

function syncPilotIntent(force) {
  const qs = computeIntentQuery();
  if (!force && qs === lastQueuedIntent) return inputFlushPromise || Promise.resolve();
  lastQueuedIntent = qs;
  if (inputFlushPromise) {
    inputPending = true;
    return inputFlushPromise;
  }
  inputFlushPromise = flushPilotIntent();
  return inputFlushPromise;
}

async function flushPilotIntent() {
  try {
    do {
      inputPending = false;
      const qs = computeIntentQuery();
      lastQueuedIntent = qs;
      const seq = ++inputSeq;
      try {
        await fetch(`/api/input?${qs}&client=${inputClientToken}&seq=${seq}`, { method: 'POST' });
      } catch (e) {}
    } while (inputPending);
  } finally {
    inputFlushPromise = null;
  }
}

function setHoldButton(name, down) {
  heldButtons[name] = down;
  void syncPilotIntent(false);
}

function selectWeapon(weaponId, btn) {
  if (btn) btn.blur();
  fetch('/api/weapon?id=' + encodeURIComponent(weaponId), { method: 'POST' }).catch(() => {});
}

function applyTacticalConfig(btn) {
  if (btn) btn.blur();
  const shipClass = document.getElementById('cfg-ship-class')?.value || 'starfighter';
  const ai = document.getElementById('cfg-enemy-ai')?.value || 'ace';
  const format = document.getElementById('cfg-format')?.value || '1v1';
  const fog = document.getElementById('cfg-fog')?.checked ? 'on' : 'off';
  const damage = document.getElementById('cfg-piercing')?.checked ? 'piercing' : 'standard';
  const rotateFuel = document.getElementById('cfg-rot-fuel')?.checked ? 'on' : 'off';
  const fuel = document.getElementById('cfg-p-fuel')?.checked ? 'on' : 'off';
  const ammo = document.getElementById('cfg-p-ammo')?.checked ? 'on' : 'off';
  const meteorites = document.getElementById('cfg-p-meteor')?.checked ? 'on' : 'off';
  const refueler = document.getElementById('cfg-p-refuel')?.checked ? 'on' : 'off';
  void restartBattle({ shipClass, ai, format, fog, damage, rotateFuel, fuel, ammo, meteorites, refueler }, btn);
}

function migrateThread(btn, targetWorkerId) {
  if (btn) btn.blur();
  const qs = targetWorkerId ? ('?target=' + encodeURIComponent(targetWorkerId)) : '';
  fetch('/api/migrate' + qs, { method: 'POST' }).catch(() => {});
}
function controlOp(op, btn) { if (btn) btn.blur(); fetch('/api/control?op=' + encodeURIComponent(op), { method: 'POST' }).catch(() => {}); }
async function restartBattle(opts, btn) {
  if (btn) btn.blur();
  heldKeys.clear();
  heldButtons.thrust = heldButtons.left = heldButtons.right = heldButtons.fire = false;
  await syncPilotIntent(true);
  const params = new URLSearchParams(opts || {});
  fetch('/api/restart?' + params.toString(), { method: 'POST' }).catch(() => {});
}

function escapeHtml(value) {
  return String(value == null ? '' : value)
    .replaceAll('&', '&amp;')
    .replaceAll('<', '&lt;')
    .replaceAll('>', '&gt;')
    .replaceAll('"', '&quot;');
}

function switchTab(tab, btn) {
  if (btn) btn.blur();
  if (activeTab === tab) return;
  activeTab = tab;
  if (tab !== 'arena' && (heldKeys.size > 0 || heldButtons.thrust || heldButtons.left || heldButtons.right || heldButtons.fire)) {
    heldKeys.clear();
    heldButtons.thrust = heldButtons.left = heldButtons.right = heldButtons.fire = false;
    void syncPilotIntent(true);
  }
  for (const name of ['arena', 'ocp', 'tournament', 'snapshot']) {
    const p = document.getElementById('panel-' + name);
    const b = document.getElementById('tab-btn-' + name);
    if (p) p.classList.toggle('active', name === tab);
    if (b) b.classList.toggle('active', name === tab);
  }
  if (tab === 'arena') {
    syncCanvasResolution();
  } else if (tab === 'tournament') {
    void refreshTournamentState();
  } else if (tab === 'ocp' && !ocpLoadedOnce) {
    void runOcpComparison();
  }
}

function renderWorkerChips(state) {
  const workers = state.workers || [];
  const key = `${state.serverInstance || 1}|${state.workerId}|${state.threadId}|${state.generation}|${workers.join(',')}`;
  if (key === lastWorkersKey) return;
  lastWorkersKey = key;

  const buildChipsInto = (container, allowRemove) => {
    if (!container) return;
    container.replaceChildren();
    for (const w of workers) {
      const isAct = w === state.workerId;
      const chip = document.createElement('span');
      chip.className = 'worker-chip' + (isAct ? ' active' : '');
      chip.title = isAct ? 'Активный поток боя' : `Нажми, чтобы перенести бой на ${w}`;
      const label = document.createElement('span');
      label.textContent = isAct ? `★ ${w}` : w;
      label.onclick = () => { if (!isAct) migrateThread(null, w); };
      chip.appendChild(label);
      if (allowRemove && workers.length > 1) {
        const rm = document.createElement('span');
        rm.className = 'chip-x';
        rm.textContent = '✕';
        rm.title = isAct ? `Остановить ${w} и эвакуировать бой!` : `Остановить воркер ${w}`;
        rm.onclick = (ev) => { ev.stopPropagation(); void scaleWorkers('remove', w); };
        chip.appendChild(rm);
      }
      container.appendChild(chip);
    }
  };
  buildChipsInto(dom.arenaWorkersBar, false);
  buildChipsInto(dom.snapWorkersBar, true);

  if (dom.snapWorkerKpis) {
    const ep = state.endpointMetrics || { accepted: 0, rateLimited: 0, rejected: 0, activeRoutes: 0 };
    dom.snapWorkerKpis.innerHTML =
      `<div class="kpi"><span>Сервер</span><strong>#${escapeHtml(state.serverInstance || 1)}</strong></div>` +
      `<div class="kpi"><span>Активный воркер</span><strong class="ok">${escapeHtml(state.workerId)}</strong></div>` +
      `<div class="kpi"><span>OS Thread ID</span><strong>#${escapeHtml(state.threadId)}</strong></div>` +
      `<div class="kpi"><span>Миграций (Gen)</span><strong>G${escapeHtml(state.generation)}</strong></div>` +
      `<div class="kpi"><span>Воркеров в пуле</span><strong>${workers.length} / 8</strong></div>` +
      `<div class="kpi"><span>Endpoint O(1)</span><strong class="ok">${ep.accepted} ok / ${ep.rateLimited} lim</strong></div>` +
      `<div class="kpi"><span>Маршрутов</span><strong>${ep.activeRoutes}</strong></div>`;
  }
}

async function scaleWorkers(op, workerId, btn) {
  if (btn) btn.blur();
  try {
    const params = new URLSearchParams({ op });
    if (workerId) params.set('workerId', workerId);
    const res = await fetch('/api/workers/scale?' + params.toString(), { method: 'POST' });
    const data = await res.json();
    if (!data.ok && data.message && dom.banner) {
      dom.banner.textContent = data.message;
    }
  } catch (e) {}
}

async function runLiveSnapshot(btn, stayOnSnapshotTab) {
  if (btn) { btn.blur(); btn.disabled = true; }
  const banner = document.getElementById('snap-live-banner');
  if (banner) banner.textContent = 'Выполняется Graceful Shutdown -> JSON -> RestoreFromSnapshotAsync...';
  try {
    const res = await fetch('/api/snapshot/live', { method: 'POST' });
    const data = await res.json();
    if (!data.ok) {
      if (banner) banner.textContent = data.message || 'Ошибка снимка.';
      return;
    }
    if (banner) {
      banner.textContent = `Сервер #${data.serverInstance} восстановлен на тике ${data.restoredTick} (${data.workerId} T#${data.threadId}) | JSON: ${data.jsonBytes} байт | Bit-Exact: ${data.bitExactMatch ? '100% ДА' : 'НЕТ'}`;
    }
    const kpis = document.getElementById('snap-live-kpis');
    if (kpis) {
      kpis.innerHTML =
        `<div class="kpi"><span>Новый сервер</span><strong>#${escapeHtml(data.serverInstance)}</strong></div>` +
        `<div class="kpi"><span>Тик (снимок -> восстановлен)</span><strong>${escapeHtml(data.capturedTick)} -> ${escapeHtml(data.restoredTick)}</strong></div>` +
        `<div class="kpi"><span>Размер JSON</span><strong>${escapeHtml(data.jsonBytes)} B</strong></div>` +
        `<div class="kpi"><span>Bit-Exact Match</span><strong class="${data.bitExactMatch ? 'ok' : 'bad'}">${data.bitExactMatch ? '100% EXACT' : 'MISMATCH'}</strong></div>` +
        `<div class="kpi"><span>Воркер</span><strong>${escapeHtml(data.workerId)} (#${escapeHtml(data.threadId)})</strong></div>`;
    }
    const pre = document.getElementById('snap-json-view');
    if (pre) pre.textContent = data.prettyJson || '{}';
    if (!stayOnSnapshotTab && dom.banner) {
      dom.banner.textContent = `JSON-снимок (${data.jsonBytes} B) -> Сервер #${data.serverInstance} восстановлен (Bit-Exact: ${data.bitExactMatch ? '100%' : 'нет'}). Подробности во вкладке «💾 JSON и Воркеры»!`;
    }
  } catch (e) {
    if (banner) banner.textContent = 'Сетевая ошибка при снятии JSON-снимка.';
  } finally {
    if (btn) btn.disabled = false;
  }
}

async function runReferenceSnapshotDemo(btn) {
  if (btn) { btn.blur(); btn.disabled = true; }
  const banner = document.getElementById('snap-demo-banner');
  if (banner) banner.textContent = 'Запуск эталонного теста Сценария 4 (тики 1..10 -> JSON -> 11..24 vs эталон)...';
  try {
    const res = await fetch('/api/snapshot/demo', { method: 'POST' });
    const data = await res.json();
    if (banner) {
      banner.textContent = `Эталон vs Восстановленный: тики ${data.referenceTick}/${data.restoredTick}, исход ${data.referenceOutcome}/${data.restoredOutcome}, Bit-Exact: ${data.bitExactMatch ? '100% ДА' : 'НЕТ'}!`;
    }
    const kpis = document.getElementById('snap-demo-kpis');
    if (kpis) {
      kpis.innerHTML =
        `<div class="kpi"><span>Split Tick</span><strong>${escapeHtml(data.splitTick)}</strong></div>` +
        `<div class="kpi"><span>Финал (Эталон / Восст.)</span><strong>${escapeHtml(data.referenceTick)} / ${escapeHtml(data.restoredTick)}</strong></div>` +
        `<div class="kpi"><span>Исход</span><strong>${escapeHtml(data.referenceOutcome)}</strong></div>` +
        `<div class="kpi"><span>JSON Bytes</span><strong>${escapeHtml(data.jsonBytes)} B</strong></div>` +
        `<div class="kpi"><span>Bit-Exact Replay</span><strong class="${data.bitExactMatch ? 'ok' : 'bad'}">${data.bitExactMatch ? '100% MATCH' : 'DIFF'}</strong></div>`;
    }
    const logEl = document.getElementById('snap-demo-log');
    if (logEl) logEl.textContent = data.log || '';
  } catch (e) {
    if (banner) banner.textContent = 'Ошибка при запуске эталонного теста.';
  } finally {
    if (btn) btn.disabled = false;
  }
}

async function runTwoProcessMigration(btn) {
  if (btn) { btn.blur(); btn.disabled = true; }
  const banner = document.getElementById('prac3-banner');
  if (banner) banner.textContent = 'Запуск Process A (--export-snapshot) -> JSON файл -> Process B (--import-snapshot)...';
  try {
    const res = await fetch('/api/snapshot/two-process', { method: 'POST' });
    const d = await res.json();
    if (banner) {
      banner.textContent = `2-Process OS Migration завершена: PID ${d.sourceProcessId} -> PID ${d.targetProcessId} (Разные ОС-процессы: ${d.differentOsProcesses ? 'ДА' : 'НЕТ'}) | Тики ${d.splitTick} -> ${d.finalTick} | Bit-Exact: ${d.finalBitExactMatch ? '100% ДА' : 'НЕТ'}!`;
    }
    const kpis = document.getElementById('prac3-kpis');
    if (kpis) {
      kpis.innerHTML =
        `<div class="kpi"><span>OS PID A -> B</span><strong class="${d.differentOsProcesses ? 'ok' : 'bad'}">${d.sourceProcessId} -> ${d.targetProcessId}</strong></div>` +
        `<div class="kpi"><span>Split / Final Tick</span><strong>${d.splitTick} -> ${d.finalTick}</strong></div>` +
        `<div class="kpi"><span>JSON Payload</span><strong>${d.snapshotJsonBytes} B</strong></div>` +
        `<div class="kpi"><span>Bit-Exact Match</span><strong class="${d.finalBitExactMatch ? 'ok' : 'bad'}">${d.finalBitExactMatch ? '100% EXACT' : 'DIFF'}</strong></div>` +
        `<div class="kpi"><span>SHA-256</span><strong>${escapeHtml((d.finalRadarSha256 || '').slice(0, 12))}</strong></div>`;
    }
  } catch (e) {
    if (banner) banner.textContent = 'Ошибка запуска 2-Process Migration.';
  } finally {
    if (btn) btn.disabled = false;
  }
}

async function runEndpointBenchmark(btn) {
  if (btn) { btn.blur(); btn.disabled = true; }
  const banner = document.getElementById('prac3-banner');
  if (banner) banner.textContent = 'Запуск синтетического бенчмарка Endpoint (1200 команд, 8 боёв, 1W vs 3W)...';
  try {
    const res = await fetch('/api/benchmark?messages=1200&sessions=8&workers=3', { method: 'POST' });
    const d = await res.json();
    if (banner) banner.textContent = d.summary || 'Бенчмарк завершён.';
    const kpis = document.getElementById('prac3-kpis');
    if (kpis && d.singleWorker && d.multiWorker) {
      kpis.innerHTML =
        `<div class="kpi"><span>1 Worker</span><strong>${d.singleWorker.messagesPerSecond} req/s</strong></div>` +
        `<div class="kpi"><span>3 Workers</span><strong class="ok">${d.multiWorker.messagesPerSecond} req/s</strong></div>` +
        `<div class="kpi"><span>Ускорение</span><strong class="ok">×${d.throughputRatio}</strong></div>` +
        `<div class="kpi"><span>Отброшено Gen&lt;N</span><strong class="warn">${d.staleGenerationMessagesRejected}</strong></div>`;
    }
  } catch (e) {
    if (banner) banner.textContent = 'Ошибка бенчмарка Endpoint.';
  } finally {
    if (btn) btn.disabled = false;
  }
}

async function runCoursePatterns(btn) {
  if (btn) { btn.blur(); btn.disabled = true; }
  const banner = document.getElementById('prac-patterns-banner');
  if (banner) banner.textContent = 'Выполняется HotSwapProxyRuleScope, Bridge O(1), 2PC Rollback, DynamicAdapter и MacroBuilder...';
  try {
    const res = await fetch('/api/ioc/patterns?moveCost=3', { method: 'POST' });
    const d = await res.json();
    if (banner) banner.textContent = d.summary || 'Паттерны проверены.';
    const kpis = document.getElementById('prac-patterns-kpis');
    if (kpis) {
      kpis.innerHTML =
        `<div class="kpi"><span>HotReload IoC</span><strong class="ok">v${d.hotReloadVersionBefore} -> v${d.hotReloadVersionAfter} (cost=${d.fuelMoveCostAfterReload})</strong></div>` +
        `<div class="kpi"><span>Bridge O(1) Stop</span><strong class="${d.bridgeStopCancelledInO1 ? 'ok' : 'bad'}">${d.bridgeStopCancelledInO1 ? 'OK' : 'FAIL'}</strong></div>` +
        `<div class="kpi"><span>2PC Rollback</span><strong class="${d.twoPhaseCommitRolledBackOnFailure ? 'ok' : 'bad'}">${d.twoPhaseCommitRolledBackOnFailure ? 'ROLLED BACK (' + d.transactionStoreValueAfterRollback + ')' : 'FAIL'}</strong></div>` +
        `<div class="kpi"><span>DynamicAdapter</span><strong class="ok">${escapeHtml(d.dynamicAdapterResult)}</strong></div>` +
        `<div class="kpi"><span>MacroBuilder / IoC Macro</span><strong>${d.macroBuilderReplicas} / ${d.ioCMacroCommandSteps}</strong></div>`;
    }
  } catch (e) {
    if (banner) banner.textContent = 'Ошибка проверки паттернов PRAC01–06.';
  } finally {
    if (btn) btn.disabled = false;
  }
}

async function runOcpComparison(btn) {
  if (btn) { btn.blur(); btn.disabled = true; }
  const seed = document.getElementById('ocp-seed')?.value || '777';
  const maxTicks = document.getElementById('ocp-ticks')?.value || '40';
  const banner = document.getElementById('ocp-banner');
  if (banner) banner.textContent = `Прогон Pure BattleCore vs Full RuleBus на Seed ${seed} (${maxTicks} тиков)...`;
  try {
    const res = await fetch(`/api/ocp/compare?seed=${encodeURIComponent(seed)}&maxTicks=${encodeURIComponent(maxTicks)}`, { method: 'POST' });
    const data = await res.json();
    ocpLoadedOnce = true;
    const pure = data.pureCore;
    const plug = data.withPlugins;
    if (banner) {
      banner.textContent = data.diverged
        ? `OCP подтверждён (Seed ${data.seed}): на одном и том же ядре BattleCore плагины изменили ход боя (${plug.ruleLogEntries} записей RuleBus, ${plug.activeMeteorites} метеоритов, ${plug.totalRefuelTransfers} заправок)!`
        : `Оба прогона завершены (Seed ${data.seed}, ${plug.ruleLogEntries} записей RuleBus). Попробуй другой Seed или больше тиков.`;
    }
    document.getElementById('ocp-pure-kpis').innerHTML =
      `<div class="kpi"><span>Тиков</span><strong>${escapeHtml(pure.ticks)}</strong></div>` +
      `<div class="kpi"><span>Исход</span><strong>${escapeHtml(pure.outcome)}</strong></div>` +
      `<div class="kpi"><span>Победитель</span><strong class="ok">${escapeHtml(pure.winner || 'Ничья')}</strong></div>` +
      `<div class="kpi"><span>Записей RuleBus</span><strong class="warn">0 (NoOp)</strong></div>`;
    document.getElementById('ocp-pure-fleets').innerHTML =
      `• <b>${escapeHtml(pure.fleet1Name)}:</b> живых ${pure.fleet1Alive}, Щит ${pure.fleet1Shield}, Корпус ${pure.fleet1Hull}<br/>` +
      `• <b>${escapeHtml(pure.fleet2Name)}:</b> живых ${pure.fleet2Alive}, Щит ${pure.fleet2Shield}, Корпус ${pure.fleet2Hull}<br/>` +
      `• <b>Ресурсы/Угрозы:</b> отключены (ядро не знает о топливе, боекомплекте, метеоритах и заправщиках).`;

    document.getElementById('ocp-plug-kpis').innerHTML =
      `<div class="kpi"><span>Тиков</span><strong>${escapeHtml(plug.ticks)}</strong></div>` +
      `<div class="kpi"><span>Исход</span><strong>${escapeHtml(plug.outcome)}</strong></div>` +
      `<div class="kpi"><span>Победитель</span><strong class="ok">${escapeHtml(plug.winner || 'Ничья')}</strong></div>` +
      `<div class="kpi"><span>Записей RuleBus</span><strong class="ok">${escapeHtml(plug.ruleLogEntries)}</strong></div>`;
    document.getElementById('ocp-plug-fleets').innerHTML =
      `• <b>${escapeHtml(plug.fleet1Name)}:</b> живых ${plug.fleet1Alive}, Щит ${plug.fleet1Shield}, Корпус ${plug.fleet1Hull}, Топл. ${plug.fleet1Fuel}, Ракет ${plug.fleet1Ammo}<br/>` +
      `• <b>${escapeHtml(plug.fleet2Name)}:</b> живых ${plug.fleet2Alive}, Щит ${plug.fleet2Shield}, Корпус ${plug.fleet2Hull}, Топл. ${plug.fleet2Fuel}, Ракет ${plug.fleet2Ammo}<br/>` +
      `• <b>Космос и логистика:</b> активных метеоритов ${plug.activeMeteorites}, выполнено заправок ${plug.totalRefuelTransfers} (+${plug.totalFuelTransferred} топл.).`;
    const pHeader = (plug.activePlugins || []).map(p => '• ' + p).join('\n');
    const pLogs = (plug.recentLogs || []).join('\n');
    document.getElementById('ocp-plug-logs').textContent = `${pHeader}\n---\n${pLogs || '(нет записей)'}`;
  } catch (e) {
    if (banner) banner.textContent = 'Ошибка при запуске OCP-сравнения.';
  } finally {
    if (btn) btn.disabled = false;
  }
}

function renderTournamentState(st, bannerMessage) {
  if (!st) return;
  const banner = document.getElementById('tourn-banner');
  if (banner && bannerMessage) banner.textContent = bannerMessage;
  else if (banner && !banner.dataset.initialized) {
    banner.dataset.initialized = '1';
    banner.textContent = `Сезон ${st.seasonId} (${st.status}) – готов к демонстрации Контекста 5.`;
  }

  const isOpen = st.status === 'Open';
  const kpis = document.getElementById('tourn-kpis');
  if (kpis) {
    kpis.innerHTML =
      `<div class="kpi"><span>Сезон</span><strong>${escapeHtml(st.seasonId)}</strong></div>` +
      `<div class="kpi"><span>Статус</span><strong class="${isOpen ? 'ok' : 'bad'}">${escapeHtml(st.status)}</strong></div>` +
      `<div class="kpi"><span>Версия снимка</span><strong>v${escapeHtml(st.version)}</strong></div>` +
      `<div class="kpi"><span>Игроков</span><strong>${escapeHtml(st.totalPlayers)}</strong></div>` +
      `<div class="kpi"><span>Событий EventBus</span><strong>${escapeHtml(st.processedReports)}</strong></div>` +
      `<div class="kpi"><span>Дублей отброшено</span><strong class="warn">${escapeHtml(st.duplicatesSkipped)}</strong></div>` +
      `<div class="kpi"><span>Экспортов аналитики</span><strong>${escapeHtml(st.analyticsExports)}</strong></div>`;
  }

  const btnDup = document.getElementById('btn-tourn-dup');
  if (btnDup) btnDup.disabled = !st.hasLastEvent;
  const btnClose = document.getElementById('btn-tourn-close');
  if (btnClose) btnClose.disabled = !isOpen;
  const btnArena = document.getElementById('btn-tourn-publish-arena');
  if (btnArena) {
    btnArena.disabled = !st.hasCompletedArenaMatch || !isOpen;
    btnArena.textContent = st.arenaMatchPublished ? '🏆 Повторить бой Арены (Дубль)' : '🏆 Опубликовать бой Арены';
  }

  const arenaBox = document.getElementById('tourn-arena-status');
  if (arenaBox) {
    if (st.hasCompletedArenaMatch) {
      arenaBox.innerHTML = `<b>Завершённый бой Арены готов:</b> ${escapeHtml(st.arenaSummary)}<br/>` +
        (st.arenaMatchPublished
          ? 'Статус: <b style="color:#34d399">уже опубликован</b>. Повторное нажатие докажет идемпотентность (<code style="color:#fbbf24">SkippedDuplicateSession</code>).'
          : 'Статус: <b style="color:#fbbf24">ожидает публикации</b>. Нажми «🏆 Опубликовать бой Арены», чтобы обновить Elo и Top-100!');
    } else {
      arenaBox.innerHTML = 'Бой на Арене ещё не завершён. Доиграй матч или включи «Демо 2×2» на вкладке «Арена» – после завершения событие <code style="color:#7dd3fc">BattleSessionCompletedEvent</code> появится здесь.';
    }
  }

  const tbody = document.getElementById('tourn-table-body');
  if (tbody) {
    const rows = st.leaderboard || [];
    if (rows.length === 0) {
      tbody.innerHTML = '<tr><td colspan="5" style="color:var(--muted)">Таблица пуста. Запусти «Мини-турнир (6 матчей)» или опубликуй бой Арены.</td></tr>';
    } else {
      tbody.innerHTML = rows.map(r => {
        const isPending = r.profileStatus === 'DeactivationRequested';
        const badge = r.isDeactivated
          ? '<span class="status-pill frozen">❄️ FROZEN (5.3)</span>'
          : (isPending
            ? '<span class="status-pill closed">⏳ ЖДЁТ КОНЦА БОЯ (5.3)</span>'
            : (r.inActiveBattle
              ? '<span class="status-pill open">⚔️ В БОЮ</span>'
              : '<span class="status-pill open">ACTIVE</span>'));
        const histBtn = `<button tabindex="-1" class="sm" onclick="loadPlayerHistory('${escapeHtml(r.playerId)}', this)">📜 История</button>`;
        const actionBtn = (!r.isDeactivated && !isPending && isOpen)
          ? `${histBtn} <button tabindex="-1" class="sm" onclick="deactivatePlayer('${escapeHtml(r.playerId)}', this)">❄️ 5.3</button>`
          : histBtn;
        return `<tr><td><b>#${r.rank}</b></td><td>${escapeHtml(r.callsign)}</td><td><b style="color:#38bdf8">${r.rating}</b></td><td>${badge}</td><td>${actionBtn}</td></tr>`;
      }).join('');
    }
  }

  const standingsWrap = document.getElementById('tourn-final-standings');
  const standingsBody = document.getElementById('tourn-standings-body');
  if (standingsWrap && standingsBody) {
    if (st.finalStandings) {
      standingsWrap.style.display = 'block';
      const fs = st.finalStandings;
      const lines = (fs.entries || []).map(e => `#${e.rank} <b>${escapeHtml(e.callsign)}</b> – ${e.rating}${e.isDeactivated ? ' [FROZEN]' : ''}`).join('<br/>');
      standingsBody.innerHTML =
        `<b>Сезон:</b> ${escapeHtml(fs.seasonId)} · <b>Финальная версия:</b> v${fs.finalVersion} · <b>Игроков:</b> ${fs.totalPlayers} (заморожено: ${fs.deactivatedCount})<br/>` +
        `<b>Закрыт (UTC):</b> ${escapeHtml(fs.closedAtUtc)}<br/><div style="margin-top:6px">${lines || 'Нет участников'}</div>`;
    } else {
      standingsWrap.style.display = 'none';
    }
  }

  const logsEl = document.getElementById('tourn-logs');
  if (logsEl) {
    const logs = st.logs || [];
    logsEl.textContent = logs.length > 0 ? logs.slice().reverse().join('\n') : 'Событий пока нет.';
  }
}

async function refreshTournamentState() {
  try {
    const res = await fetch('/api/tournament/state');
    if (res.ok) renderTournamentState(await res.json(), null);
  } catch (e) {}
}

async function runTournamentAction(url, btn) {
  if (btn) { btn.blur(); btn.disabled = true; }
  let resultData = null;
  let failed = false;
  try {
    const res = await fetch(url, { method: 'POST' });
    resultData = await res.json();
  } catch (e) {
    failed = true;
  } finally {
    if (btn) btn.disabled = false;
  }
  if (failed) {
    const banner = document.getElementById('tourn-banner');
    if (banner) banner.textContent = 'Ошибка при обращении к API Контекста 5.';
  } else if (resultData) {
    renderTournamentState(resultData.state, resultData.message || null);
  }
}

async function deactivatePlayer(playerId, btn) {
  await runTournamentAction('/api/tournament/deactivate?playerId=' + encodeURIComponent(playerId), btn);
}

async function loadPlayerHistory(playerId, btn) {
  if (btn) btn.blur();
  try {
    const res = await fetch('/api/tournament/history?playerId=' + encodeURIComponent(playerId));
    const data = await res.json();
    const wrap = document.getElementById('tourn-history-wrap');
    const title = document.getElementById('tourn-history-title');
    const summary = document.getElementById('tourn-history-summary');
    const tbody = document.getElementById('tourn-history-body');
    if (!wrap || !data.ok) return;
    wrap.style.display = 'block';
    if (title) title.textContent = `История матчей: ${data.callsign} (PlayerRatedMatchHistory)`;
    if (summary) {
      summary.innerHTML = `<b>Elo:</b> ${data.currentRating} · <b>Статус:</b> ${escapeHtml(data.status)} · <b>Матчей:</b> ${data.totalMatches} (W:${data.wins} / L:${data.losses} / D:${data.draws})`;
    }
    if (tbody) {
      const entries = data.entries || [];
      tbody.innerHTML = entries.length === 0
        ? '<tr><td colspan="6" style="color:var(--muted)">Нет рейтинговых матчей.</td></tr>'
        : entries.slice().reverse().map(e => {
            const sign = e.appliedDelta >= 0 ? '+' : '';
            const dampCol = e.multiplier < 1 ? '#fbbf24' : '#34d399';
            return `<tr><td><code>${escapeHtml(e.sessionId)}</code></td><td>${escapeHtml(e.opponent)}</td><td>${escapeHtml(e.outcome)}</td><td>${e.ratingBefore} -> <b>${e.ratingAfter}</b> (${sign}${e.appliedDelta})</td><td style="color:${dampCol}">×${e.multiplier}</td><td>${e.ticks}</td></tr>`;
          }).join('');
    }
  } catch (e) {}
}

async function publishArenaFromToolbar(btn) {
  if (btn) btn.blur();
  switchTab('tournament');
  await runTournamentAction('/api/tournament/publish-arena', null);
}

function normalizeControlCode(e) {
  const known = ['KeyW','ArrowUp','KeyA','ArrowLeft','KeyD','ArrowRight','Space','KeyF','KeyM','KeyP','KeyN','KeyR','KeyV','Escape','Digit1','Digit2','Digit3'];
  if (known.includes(e.code)) return e.code;
  const low = (e.key || '').toLowerCase();
  return ruCharToCode[low] || '';
}

window.addEventListener('keydown', (e) => {
  if (e.ctrlKey || e.metaKey || e.altKey) return;
  const tag = document.activeElement ? document.activeElement.tagName : '';
  if (tag === 'INPUT' || tag === 'TEXTAREA' || tag === 'SELECT') return;
  if (activeTab !== 'arena' && !isFullscreen) return;
  const code = normalizeControlCode(e);
  if (!code) return;
  if (['ArrowUp','ArrowDown','ArrowLeft','ArrowRight','Space'].includes(code)) e.preventDefault();

  if (['KeyW','ArrowUp','KeyA','ArrowLeft','KeyD','ArrowRight','Space','KeyF'].includes(code)) {
    if (!heldKeys.has(code)) {
      heldKeys.add(code);
      void syncPilotIntent(false);
    }
    return;
  }

  if (e.repeat) return;
  if (code === 'KeyM') migrateThread();
  else if (code === 'KeyP') controlOp('pause');
  else if (code === 'KeyN') controlOp('step');
  else if (code === 'KeyR') void restartBattle({});
  else if (code === 'KeyV') toggleFullscreen();
  else if (code === 'Digit1') selectWeapon('rapid-plasma');
  else if (code === 'Digit2') selectWeapon('rt-laser');
  else if (code === 'Digit3') selectWeapon('rt-torpedo');
  else if (code === 'Escape' && isFullscreen) toggleFullscreen();
});

window.addEventListener('keyup', (e) => {
  const code = normalizeControlCode(e);
  if (code && heldKeys.delete(code)) {
    void syncPilotIntent(false);
  }
});

window.addEventListener('blur', () => {
  if (heldKeys.size > 0 || heldButtons.thrust || heldButtons.left || heldButtons.right || heldButtons.fire) {
    heldKeys.clear();
    heldButtons.thrust = heldButtons.left = heldButtons.right = heldButtons.fire = false;
    void syncPilotIntent(true);
  }
});

async function pollStateOnce() {
  try {
    const res = await fetch('/api/state');
    if (res.ok) enqueueServerState(await res.json());
  } catch (e) {}
}

const evtSource = new EventSource('/api/stream');
evtSource.onmessage = (msg) => {
  try { enqueueServerState(JSON.parse(msg.data)); } catch (e) {}
};
evtSource.onerror = () => {
  setTimeout(pollStateOnce, 600);
};

pollStateOnce();
requestAnimationFrame(renderLoop);
</script>
</body>
</html>
""";
}
