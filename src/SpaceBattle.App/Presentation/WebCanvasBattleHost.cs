using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

using SpaceBattle.App.Bots;
using SpaceBattle.App.Composition;
using SpaceBattle.BattleCore.Abstractions;
using SpaceBattle.BattleCore.Entities;
using SpaceBattle.BattleCore.Execution;
using SpaceBattle.BattleCore.Policies;
using SpaceBattle.BattleCore.Session;
using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;
using SpaceBattle.Rules.Bus;
using SpaceBattle.Rules.Meteorites;
using SpaceBattle.Rules.Refueling;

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

    private static readonly JsonSerializerOptions WebJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
    };

    private readonly SpaceBattleCompositionRoot _root;
    private readonly HttpListener _listener = new();
    private readonly SemaphoreSlim _sessionGate = new(1, 1);
    private readonly ConcurrentDictionary<long, Channel<string>> _sseChannels = new();
    private readonly Dictionary<string, Action<RealTimePilotCommandSource>> _oneShotHandlers;
    private readonly Dictionary<string, Func<HttpListenerContext, CancellationToken, Task>> _routes;
    private readonly CancellationTokenSource _lifetimeCts = new();
    private readonly CountdownEvent _activeRequests = new(1);

    private BattleExecutionServer? _server;
    private RoutedSessionHandle? _routedHandle;
    private BattleSessionExecutionProxy? _proxy;
    private AssembledBattleSetup? _setup;
    private RealTimePilotCommandSource? _humanPilot;
    private SectorRadarSnapshot? _latestRadar;
    private IReadOnlyList<IDomainEvent> _latestTickEvents = [];
    private string _activeWorkerId = "worker-1";
    private bool _humanControlled = true;
    private bool _withRulePlugins = true;
    private bool _realTimeRunning = true;
    private bool _waitingFirstInput = true;
    private int _seed = 2026;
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
            ["/api/input"] = HandleInputStateAsync,
            ["/api/command"] = HandleOneShotCommandAsync,
            ["/api/migrate"] = HandleMigrateAsync,
            ["/api/control"] = HandleControlAsync,
            ["/api/restart"] = HandleRestartAsync,
        };
    }

    public int Port { get; }

    public Uri BaseUri { get; }

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        await InitializeBattleAsync(cancellationToken).ConfigureAwait(false);
        _listener.Start();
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

        WorkerOptions workerOptions = WorkerOptions.Create(
            inputQueueCapacity: 256,
            maxInputBatchSize: 16,
            maxMessagesPerGameQuantum: 8,
            maxForwardingHops: 8,
            idleWaitTimeout: TimeSpan.FromMilliseconds(1),
            orphanIdleTimeout: TimeSpan.FromMinutes(10)).Value;

        _server = new BattleExecutionServer(_root.TimeProvider, workerOptions, initialWorkerCount: 2);
        _activeWorkerId = "worker-1";
        _realTimeRunning = true;
        Volatile.Write(ref _waitingFirstInput, _humanControlled);
        _lastStepTimestamp = 0;

        RealTimePilotCommandSource pilot = new(SpaceBattleCompositionRoot.RapidPlasmaId, weaponCooldownTicks: 4);
        Volatile.Write(ref _humanPilot, pilot);

        SessionId sessionId = SessionId.New();
        _setup = _root.CreateRealTimeArenaSetup(
            sessionId,
            _seed,
            maxTicks: MaxTicksPerMatch,
            withRulePlugins: _withRulePlugins,
            humanControlled: _humanControlled,
            humanPilot: pilot);

        _routedHandle = await _root
            .RegisterRoutedGameAsync(_server, _setup, preferredWorkerId: _activeWorkerId, cancellationToken)
            .ConfigureAwait(false);
        _proxy = _routedHandle.Proxy;

        _latestRadar = await _proxy.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
        _latestTickEvents = [];

        string modeLabel = _humanControlled ? "Ты vs ИИ" : "Демо 2×2 (Боты)";
        string rulesLabel = _withRulePlugins ? "RuleBus: ON" : "RuleBus: OFF (чистый BattleCore)";
        _lastBanner = _waitingFirstInput
            ? string.Create(CultureInfo.InvariantCulture, $"Готов ({modeLabel} | {rulesLabel}) – нажми W/A/D/Space (Ц/Ф/В/А) для старта, V/М – полный экран!")
            : string.Create(CultureInfo.InvariantCulture, $"Бой запущен ({modeLabel} | {rulesLabel} | 60 FPS | 144×81 | Seed {_seed})");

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
        string? broadcastJson = null;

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

            broadcastJson = await StepSingleTickUnderLockAsync(cancellationToken).ConfigureAwait(false);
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

    private async Task<string?> StepSingleTickUnderLockAsync(CancellationToken cancellationToken)
    {
        if (_proxy is null || _latestRadar is null || _latestRadar.Status != BattleSessionStatus.Running)
        {
            return null;
        }

        DomainResult<TickExecutionReport> stepResult = await _proxy
            .StepTickAsync(cancellationToken)
            .ConfigureAwait(false);

        if (stepResult.IsFailure)
        {
            return null;
        }

        _latestRadar = stepResult.Value.RadarSnapshot;
        _latestTickEvents = stepResult.Value.TickEvents;
        _lastStepTimestamp = _root.TimeProvider.GetTimestamp();

        if (stepResult.Value.Status == BattleSessionStatus.Completed)
        {
            string summary = stepResult.Value.Outcome.Status == VictoryEvaluationStatus.Victory
                && stepResult.Value.Outcome.WinnerPlayerId is { } winId
                    ? string.Create(CultureInfo.InvariantCulture, $"Победитель: {_root.ResolvePlayerCallsign(winId)}")
                    : "Ничья";
            _lastBanner = string.Create(
                CultureInfo.InvariantCulture,
                $"Бой завершён на тике {stepResult.Value.TickNumber} – {summary}!");
        }

        return JsonSerializer.Serialize(BuildStatePayload(_latestRadar, _latestTickEvents), WebJsonOptions);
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

        string? broadcastJson = null;
        if (accepted && anyPressed && Volatile.Read(ref _waitingFirstInput))
        {
            await _sessionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_humanControlled && _waitingFirstInput && ReferenceEquals(_humanPilot, fastPilot))
                {
                    Volatile.Write(ref _waitingFirstInput, false);
                    _lastBanner = "Полёт начат! Маневрируй (W/A/D или Ц/Ф/В) и стреляй (Space/А) на ходу!";
                    broadcastJson = await StepSingleTickUnderLockAsync(cancellationToken).ConfigureAwait(false);
                }
            }
            finally
            {
                _ = _sessionGate.Release();
            }
        }

        if (broadcastJson is not null)
        {
            BroadcastSseJson(broadcastJson);
        }

        await WriteTextResponseAsync(context.Response, 200, "application/json; charset=utf-8", "{\"ok\":true}")
            .ConfigureAwait(false);
    }

    private async Task HandleOneShotCommandAsync(HttpListenerContext context, CancellationToken cancellationToken)
    {
        string action = context.Request.QueryString["action"] ?? string.Empty;
        bool accepted = false;
        string? broadcastJson = null;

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
                    broadcastJson = await StepSingleTickUnderLockAsync(cancellationToken).ConfigureAwait(false);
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

        string responseJson = JsonSerializer.Serialize(new { accepted, action }, WebJsonOptions);
        await WriteTextResponseAsync(context.Response, 200, "application/json; charset=utf-8", responseJson)
            .ConfigureAwait(false);
    }

    private async Task HandleMigrateAsync(HttpListenerContext context, CancellationToken cancellationToken)
    {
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
                string nextWorkerId = string.Equals(_activeWorkerId, "worker-1", StringComparison.Ordinal)
                    ? "worker-2"
                    : "worker-1";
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
                    };

                    _latestRadar = await _proxy.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
                    broadcastJson = JsonSerializer.Serialize(BuildStatePayload(_latestRadar, []), WebJsonOptions);
                }
                else
                {
                    payload = new { ok = false, message = result.Error.Message };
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

    private async Task HandleControlAsync(HttpListenerContext context, CancellationToken cancellationToken)
    {
        string op = context.Request.QueryString["op"] ?? string.Empty;
        string? broadcastJson = null;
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
                broadcastJson = await StepSingleTickUnderLockAsync(cancellationToken).ConfigureAwait(false);
            }

            pausedSnapshot = !_realTimeRunning;
        }
        finally
        {
            _ = _sessionGate.Release();
        }

        if (broadcastJson is not null)
        {
            BroadcastSseJson(broadcastJson);
        }

        string json = JsonSerializer.Serialize(new { paused = pausedSnapshot, autoTick = !pausedSnapshot }, WebJsonOptions);
        await WriteTextResponseAsync(context.Response, 200, "application/json; charset=utf-8", json)
            .ConfigureAwait(false);
    }

    private async Task HandleRestartAsync(HttpListenerContext context, CancellationToken cancellationToken)
    {
        string? mode = context.Request.QueryString["mode"];
        string? rules = context.Request.QueryString["rules"];
        bool humanAfter;
        bool rulesAfter;
        int seedAfter;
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
            }
            else if (string.Equals(rules, "off", StringComparison.OrdinalIgnoreCase))
            {
                _withRulePlugins = false;
            }

            _seed++;
            humanAfter = _humanControlled;
            rulesAfter = _withRulePlugins;
            seedAfter = _seed;
            initialJson = await InitializeBattleUnderLockAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _ = _sessionGate.Release();
        }

        BroadcastSseJson(initialJson);

        string json = JsonSerializer.Serialize(
            new { restarted = true, seed = seedAfter, human = humanAfter, rules = rulesAfter },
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
    }

    private object BuildStatePayload(SectorRadarSnapshot radar, IReadOnlyList<IDomainEvent> tickEvents)
    {
        // Strictly Thread-Confined read: only consumes the immutable Volatile.Read snapshot published by BattleWorker.
        RuleTelemetrySnapshot? ruleSnap = _setup?.RuleBundle?.CaptureLatestSnapshot();
        double dockingRadius = _setup?.RuleBundle?.RefuelerDockingRadius ?? 10.0;

        Dictionary<ShipId, (ShipTelemetry Telemetry, int FleetIndex)> shipPositions = [];
        List<object> shipsPayload = [];

        for (int f = 0; f < radar.Fleets.Count; f++)
        {
            FleetTelemetrySnapshot fleet = radar.Fleets[f];
            for (int s = 0; s < fleet.Ships.Count; s++)
            {
                ShipTelemetry ship = fleet.Ships[s];
                shipPositions[ship.Id] = (ship, f);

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
            missilesPayload.Add(new
            {
                id = missile.Id.Value.ToString("N"),
                fleetIndex = fleetIdx,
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

        List<string> activePlugins = [];
        List<string> recentLogs = [];
        if (ruleSnap is not null)
        {
            for (int i = 0; i < ruleSnap.AttachedPlugins.Count; i++)
            {
                RulePluginDescriptor plugin = ruleSnap.AttachedPlugins[i];
                string hooks = (plugin.HasActionInterceptor, plugin.HasTickPhaseHook) switch
                {
                    (true, true) => "action+tick",
                    (true, false) => "action",
                    (false, true) => "tick",
                    _ => "passive",
                };
                activePlugins.Add(string.Create(
                    CultureInfo.InvariantCulture,
                    $"[P{plugin.Priority}] {plugin.Id.Value} ({hooks})"));
            }

            for (int i = 0; i < ruleSnap.RecentRuleLogs.Count; i++)
            {
                RuleExecutionLogEntry entry = ruleSnap.RecentRuleLogs[i];
                string detail = string.IsNullOrEmpty(entry.ErrorCode) ? string.Empty : $" ({entry.ErrorCode})";
                recentLogs.Add(string.Create(
                    CultureInfo.InvariantCulture,
                    $"T{entry.TickNumber} [{entry.RuleId.Value}] {entry.Outcome}: {entry.Detail}{detail}"));
            }
        }

        int cooldownRemaining = 0;
        int cooldownMax = _humanPilot?.WeaponCooldownInterval ?? 5;
        if (_humanPilot is not null)
        {
            cooldownRemaining = Math.Max(0, _humanPilot.NextWeaponReadyTick - (radar.TickNumber + 1));
        }

        return new
        {
            sessionId = radar.SessionId.Value.ToString("N"),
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
            paused = !_realTimeRunning,
            waitingStart = _waitingFirstInput,
            humanMode = _humanControlled,
            rulesEnabled = _withRulePlugins,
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
    height: 100dvh; overflow: hidden; display: flex; flex-direction: column; padding: 8px 12px; gap: 8px;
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

  .layout {
    flex: 1 1 0; min-height: 0; display: grid; grid-template-columns: minmax(0, 1fr) 316px;
    grid-template-rows: minmax(0, 1fr); gap: 10px;
  }
  .card {
    background: var(--panel); border: 1px solid var(--border); border-radius: 12px;
    box-shadow: 0 16px 38px rgba(0,0,0,0.52);
  }
  .arena-card {
    display: flex; flex-direction: column; min-height: 0; min-width: 0; padding: 9px; gap: 7px;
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
  .toolbar { flex: 0 0 auto; display: flex; flex-wrap: wrap; gap: 5px; }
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

  .side-card {
    display: flex; flex-direction: column; min-height: 0; overflow-y: auto; padding: 10px 12px;
    scrollbar-width: thin; scrollbar-color: #253b60 transparent;
  }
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
  body.is-fullscreen .side-card,
  body.is-fullscreen .banner,
  body.is-fullscreen .toolbar { display: none !important; }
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
    body:not(.is-fullscreen) .canvas-stage { container-type: inline-size; aspect-ratio: 16 / 9; }
    body:not(.is-fullscreen) .canvas-wrap { width: 100%; height: 100%; }
  }
</style>
</head>
<body>
  <div class="header">
    <div class="brand">
      <div class="title">SPACE BATTLE – DEEP SECTOR ARENA</div>
      <span class="pill-live">60 FPS · 20 HZ · 48-DIR VECTOR</span>
    </div>
    <div class="badges">
      <div class="badge">FPS: <strong id="b-fps">60</strong></div>
      <div class="badge">Тик: <strong id="b-tick">0</strong></div>
      <div class="badge" id="badge-worker">Поток: <strong id="b-worker">-</strong> (#<strong id="b-thread">0</strong> · G<strong id="b-gen">0</strong>)</div>
      <div class="badge">Статус: <strong id="b-status">Running</strong></div>
    </div>
  </div>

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
        <button tabindex="-1" class="primary" id="btn-move" onpointerdown="event.preventDefault(); setHoldButton('thrust', true)" onpointerup="setHoldButton('thrust', false)" onpointerleave="setHoldButton('thrust', false)" onpointercancel="setHoldButton('thrust', false)">▲ Газ (W/Ц)</button>
        <button tabindex="-1" id="btn-left" onpointerdown="event.preventDefault(); setHoldButton('left', true)" onpointerup="setHoldButton('left', false)" onpointerleave="setHoldButton('left', false)" onpointercancel="setHoldButton('left', false)">↺ Лево (A/Ф)</button>
        <button tabindex="-1" id="btn-right" onpointerdown="event.preventDefault(); setHoldButton('right', true)" onpointerup="setHoldButton('right', false)" onpointerleave="setHoldButton('right', false)" onpointercancel="setHoldButton('right', false)">↻ Право (D/В)</button>
        <button tabindex="-1" class="fire" id="btn-fire" onpointerdown="event.preventDefault(); setHoldButton('fire', true)" onpointerup="setHoldButton('fire', false)" onpointerleave="setHoldButton('fire', false)" onpointercancel="setHoldButton('fire', false)">★ ОГОНЬ (Space/А)</button>
        <button tabindex="-1" class="accent" onclick="migrateThread(this)">⇄ Поток (M/Ь)</button>
        <button tabindex="-1" onclick="controlOp('pause', this)" id="btn-pause">Пауза (P/З)</button>
        <button tabindex="-1" onclick="restartBattle({mode: currentHuman ? 'bots' : 'human'}, this)" id="btn-mode">Режим: Ты vs ИИ</button>
        <button tabindex="-1" class="rules-on" onclick="restartBattle({rules: currentRules ? 'off' : 'on'}, this)" id="btn-rules">RuleBus: ON</button>
        <button tabindex="-1" onclick="restartBattle({}, this)">↻ Рестарт (R/К)</button>
        <button tabindex="-1" class="fs-btn" onclick="toggleFullscreen(this)" id="btn-fs">⛶ Полный экран (V/М)</button>
      </div>
    </div>

    <div class="card side-card">
      <div class="section-title" style="margin-top:0">Управление (RU и EN)</div>
      <div class="guide">
        • <b>Плавный полёт:</b> зажимай вместе <kbd>W</kbd>/<kbd>Ц</kbd>/<kbd>↑</kbd> (тяга), <kbd>A</kbd>/<kbd>Ф</kbd> и <kbd>D</kbd>/<kbd>В</kbd> (плавный вираж 48 курсов) и <kbd>Space</kbd>/<kbd>А</kbd> (торпеды).<br/>
        • <b>Орбитальные танкеры:</b> бирюзовый заправляет твой истребитель, янтарно-алый – вражеский.<br/>
        • <kbd>V</kbd>/<kbd>М</kbd> – полноэкранный режим со стеклянным HUD, <kbd>M</kbd>/<kbd>Ь</kbd> – перенос потока, <kbd>P</kbd>/<kbd>З</kbd> – пауза, <kbd>R</kbd>/<kbd>К</kbd> – рестарт.
      </div>
      <div class="section-title">Корабли и ресурсы</div>
      <div id="ships-panel"></div>
      <div class="section-title" id="logs-title">Журнал плагинов (RuleBus: ON)</div>
      <div class="logs" id="logs-panel">Загрузка плагинов...</div>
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
  btnFs: document.getElementById('btn-fs'),
  shipsPanel: document.getElementById('ships-panel'),
  fsShipsPanel: document.getElementById('fs-ships-panel'),
  logsTitle: document.getElementById('logs-title'),
  logsPanel: document.getElementById('logs-panel'),
};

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

  sprites = {
    vanguard,
    talon,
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

function drawTorpedo(px, py, vx, vy, fleetIndex, trailPts) {
  const sp = ensureSpriteCache();
  const isFriendly = fleetIndex === 0;
  const ang = Math.atan2(-vy, vx);

  // 1. Decaying multi-segment plasma wake trail (additive, zero string allocs)
  if (trailPts && trailPts.length >= 2) {
    ctx.save();
    ctx.globalCompositeOperation = 'lighter';
    ctx.lineCap = 'round';
    const outerCol = isFriendly ? '#38bdf8' : '#fb7185';
    const coreCol = isFriendly ? '#e0f2fe' : '#fef3c7';
    for (let i = 1; i < trailPts.length; i++) {
      const f = i / (trailPts.length - 1);
      ctx.strokeStyle = outerCol;
      ctx.globalAlpha = f * f * 0.45;
      ctx.lineWidth = 1.5 + f * 5.2;
      ctx.beginPath();
      ctx.moveTo(trailPts[i - 1].x, trailPts[i - 1].y);
      ctx.lineTo(trailPts[i].x, trailPts[i].y);
      ctx.stroke();

      ctx.strokeStyle = coreCol;
      ctx.globalAlpha = f * f * 0.75;
      ctx.lineWidth = 0.8 + f * 1.6;
      ctx.beginPath();
      ctx.moveTo(trailPts[i - 1].x, trailPts[i - 1].y);
      ctx.lineTo(trailPts[i].x, trailPts[i].y);
      ctx.stroke();
    }
    ctx.restore();
  }

  // 2. Pre-rendered 2x torpedo dart + warhead bloom sprite (1 GPU blit)
  ctx.save();
  ctx.translate(px, py);
  ctx.rotate(ang);
  ctx.drawImage(isFriendly ? sp.torpedoFriendly : sp.torpedoEnemy, -18, -18, 36, 36);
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
  drawArena(now, dt, t);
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
      fx = refInfo.rx + Math.cos(-refInfo.refAng) * 19.5;
      fy = refInfo.ry + Math.sin(-refInfo.refAng) * 19.5;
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
    drawTorpedo(px, py, ms.vx, ms.vy, ms.fleetIndex, pts);
  }
  for (const id of missileTrails.keys()) { if (!activeMsIds.has(id)) missileTrails.delete(id); }

  for (let i = dyingMissiles.length - 1; i >= 0; i--) {
    const dm = dyingMissiles[i];
    dm.age += dt;
    const u = Math.min(1, dm.age / dm.duration);
    const [px, py] = toScreen(b, lerp(dm.startX, dm.endX, u), lerp(dm.startY, dm.endY, u));
    dm.trail.push({ x: px, y: py });
    if (dm.trail.length > 10) dm.trail.shift();
    drawTorpedo(px, py, dm.vx, dm.vy, dm.fleetIndex, dm.trail);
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
      const pulse = 26 + Math.sin(now * 0.0065) * 0.9;
      ctx.strokeStyle = isFriendly ? 'rgba(56, 189, 248, 0.44)' : 'rgba(251, 113, 133, 0.40)';
      ctx.lineWidth = 1.8;
      ctx.beginPath();
      ctx.arc(sx, sy, pulse, -Math.PI / 2, -Math.PI / 2 + Math.PI * 2 * shFrac);
      ctx.stroke();
    }

    // Weapon cooldown ring & low-fuel warning arc for player
    const cdMax = Math.max(1, state.cooldownMax || 5);
    const readyFrac = 1 - Math.min(1, (state.cooldownRemaining || 0) / cdMax);
    if (isFriendly && state.humanMode) {
      ctx.strokeStyle = readyFrac >= 1 ? 'rgba(52, 211, 153, 0.62)' : 'rgba(251, 191, 36, 0.52)';
      ctx.lineWidth = 1.5;
      ctx.beginPath();
      ctx.arc(sx, sy, 31, Math.PI * 0.72, Math.PI * 0.72 + Math.PI * 1.56 * readyFrac);
      ctx.stroke();
    }

    const lowFuel = sh.fuelCap > 0 && (sh.fuel / sh.fuelCap) <= 0.30;
    if (lowFuel && isFriendly && state.humanMode) {
      const fa = 0.45 + 0.45 * Math.sin(now * 0.012);
      ctx.strokeStyle = `rgba(251, 191, 36, ${fa.toFixed(2)})`;
      ctx.lineWidth = 1.5;
      ctx.setLineDash([4, 4]);
      ctx.beginPath(); ctx.arc(sx, sy, 35, 0, Math.PI * 2); ctx.stroke();
      ctx.setLineDash([]);
    }

    ctx.save();
    ctx.translate(sx, sy);
    ctx.rotate(-iAng);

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

    if (isFriendly) {
      drawVanguardFighter(now, moved);
    } else {
      drawCrimsonTalon(now, moved);
    }
    ctx.restore();

    // Compact tactical callsign & micro hull/shield bar
    ctx.font = 'bold 11px "Segoe UI", sans-serif';
    ctx.fillStyle = labelColor;
    ctx.textAlign = 'center';
    ctx.fillText(sh.player, sx, sy - 35);
    if (lowFuel && isFriendly && state.humanMode) {
      ctx.font = 'bold 9.5px Consolas, monospace';
      ctx.fillStyle = '#fbbf24';
      ctx.fillText('LOW FUEL', sx, sy + 43);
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
    dom.bWorker.textContent = state.workerId;
    dom.bThread.textContent = state.threadId;
    dom.bGen.textContent = state.generation;
    dom.bStatus.textContent = state.status;
    dom.btnPause.textContent = state.paused ? 'Продолжить (P/З)' : 'Пауза (P/З)';
    dom.btnMode.textContent = state.humanMode ? 'Режим: Ты vs ИИ' : 'Режим: Демо 2×2';
    dom.btnRules.textContent = state.rulesEnabled ? 'RuleBus: ON' : 'RuleBus: OFF';
    dom.btnRules.classList.toggle('rules-on', !!state.rulesEnabled);
    dom.btnRules.classList.toggle('rules-off', !state.rulesEnabled);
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

function migrateThread(btn) { if (btn) btn.blur(); fetch('/api/migrate', { method: 'POST' }).catch(() => {}); }
function controlOp(op, btn) { if (btn) btn.blur(); fetch('/api/control?op=' + encodeURIComponent(op), { method: 'POST' }).catch(() => {}); }
async function restartBattle(opts, btn) {
  if (btn) btn.blur();
  heldKeys.clear();
  heldButtons.thrust = heldButtons.left = heldButtons.right = heldButtons.fire = false;
  await syncPilotIntent(true);
  const params = new URLSearchParams(opts || {});
  fetch('/api/restart?' + params.toString(), { method: 'POST' }).catch(() => {});
}

function normalizeControlCode(e) {
  const known = ['KeyW','ArrowUp','KeyA','ArrowLeft','KeyD','ArrowRight','Space','KeyF','KeyM','KeyP','KeyN','KeyR','KeyV','Escape'];
  if (known.includes(e.code)) return e.code;
  const low = (e.key || '').toLowerCase();
  return ruCharToCode[low] || '';
}

window.addEventListener('keydown', (e) => {
  if (e.ctrlKey || e.metaKey || e.altKey) return;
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
