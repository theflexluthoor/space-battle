using System.Globalization;
using System.Net;
using System.Text.Json;

using SpaceBattle.App.Bots;
using SpaceBattle.App.Composition;
using SpaceBattle.App.Endpoint;
using SpaceBattle.App.Presentation;
using SpaceBattle.BattleCore.Commands;
using SpaceBattle.BattleCore.Entities;
using SpaceBattle.BattleCore.Execution;
using SpaceBattle.BattleCore.Session;
using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;
using SpaceBattle.Tournament.Leaderboard;
using SpaceBattle.Tournament.Services;

namespace SpaceBattle.App.Demo;

/// <summary>
/// Summary report produced by the live bot battle with thread migration scenario.
/// </summary>
public sealed record LiveBattleMigrationSummary(
    SectorRadarSnapshot FinalRadar,
    string InitialWorkerId,
    int InitialThreadId,
    string FinalWorkerId,
    int FinalThreadId,
    long FinalGeneration);

/// <summary>
/// Summary report produced by the end-to-end mini-tournament scenario (Context 3 -> 4 -> 5).
/// </summary>
public sealed record MiniTournamentSummary(
    int MatchesExecuted,
    int DuplicateEventsSkipped,
    LeaderboardSnapshot Top100BeforeClosure,
    PlayerDeactivationReport DeactivationReport,
    SeasonFinalStandings FinalStandings);

/// <summary>
/// High-level Facade orchestrating all Step 15 demonstration scenarios across Contexts 3, 4, 5,
/// multi-threaded migration, OCP comparison, JSON snapshot/restore, compact console 2D, and 60 FPS Canvas arena.
/// </summary>
public sealed class TournamentDemoFacade
{
    private readonly SpaceBattleCompositionRoot _root;
    private readonly TextWriter _output;

    public TournamentDemoFacade(SpaceBattleCompositionRoot root, TextWriter? output = null)
    {
        ArgumentNullException.ThrowIfNull(root);
        _root = root;
        _output = output ?? Console.Out;
    }

    public async Task<LiveBattleMigrationSummary> RunLiveBotBattleWithMigrationAsync(
        bool interactive,
        int maxDemoTicks = 28,
        CancellationToken cancellationToken = default)
    {
        if (!interactive)
        {
            _output.WriteLine("=== Scenario 1: Live 2D Battle (Bot vs Bot) + Live Thread Migration ===");
        }

        WorkerOptions options = WorkerOptions.Create(
            inputQueueCapacity: 256,
            maxInputBatchSize: 16,
            maxMessagesPerGameQuantum: 8,
            maxForwardingHops: 8,
            idleWaitTimeout: TimeSpan.FromMilliseconds(5),
            orphanIdleTimeout: TimeSpan.FromMinutes(5)).Value;

        using BattleExecutionServer server = new(_root.TimeProvider, options, initialWorkerCount: 2);
        SessionId sessionId = SessionId.New();
        AssembledBattleSetup setup = _root.CreateStandardDuelSetup(
            sessionId,
            seed: 4242,
            maxTicks: maxDemoTicks,
            withRulePlugins: true,
            firstPlayerId: _root.CreateNamedPlayerId("valkyrie-ai"),
            secondPlayerId: _root.CreateNamedPlayerId("phantom-ai"),
            firstBotFactory: static () => new HunterBot(SpaceBattleCompositionRoot.PlasmaTorpedoId),
            secondBotFactory: static () => new KiterBot(SpaceBattleCompositionRoot.PulseLaserId));

        using RoutedSessionHandle handle = await _root
            .RegisterRoutedGameAsync(server, setup, preferredWorkerId: "worker-1", cancellationToken)
            .ConfigureAwait(false);
        BattleSessionExecutionProxy proxy = handle.Proxy;

        using ConsoleBattleSpectator spectator = new(_output, clearBeforeRender: interactive);
        string initialWorkerId = proxy.CurrentWorkerId;
        int initialThreadId = proxy.LastExecutedThreadId;
        int migrateAtTick = Math.Max(4, maxDemoTicks / 3);
        bool migratedOnce = false;
        bool paused = false;
        string banner = "Running on worker-1 with full RuleBus (Fuel, Ammo, Meteorites, Refueler)";

        SectorRadarSnapshot latestRadar = await proxy.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);

        while (latestRadar.Status == BattleSessionStatus.Running && !cancellationToken.IsCancellationRequested)
        {
            if (interactive && Console.KeyAvailable)
            {
                ConsoleKeyInfo key = Console.ReadKey(intercept: true);
                char ch = char.ToLowerInvariant(key.KeyChar);
                if (key.Key == ConsoleKey.Q || key.Key == ConsoleKey.Escape || ch == 'й' || ch == 'q')
                {
                    break;
                }

                if (key.Key == ConsoleKey.Spacebar)
                {
                    paused = !paused;
                    banner = paused ? "Paused by user." : "Resumed.";
                }
                else if (key.Key == ConsoleKey.M || ch == 'ь' || ch == 'm')
                {
                    banner = await ToggleWorkerMigrationAsync(server, proxy, cancellationToken).ConfigureAwait(false);
                    migratedOnce = true;
                }
                else if ((key.Key == ConsoleKey.N || ch == 'т' || ch == 'n') && paused)
                {
                    DomainResult<TickExecutionReport> manualStep = await proxy
                        .StepTickAsync(cancellationToken)
                        .ConfigureAwait(false);
                    if (manualStep.IsSuccess)
                    {
                        latestRadar = manualStep.Value.RadarSnapshot;
                        spectator.RenderFrame(new BattleSpectatorFrame(
                            latestRadar,
                            proxy.CurrentWorkerId,
                            proxy.LastExecutedThreadId,
                            proxy.MigrationGeneration,
                            manualStep.Value.TickEvents,
                            setup.RuleBundle,
                            paused,
                            banner,
                            PlayerNameResolver: _root.ResolvePlayerCallsign,
                            ShowRuleLog: !interactive));
                    }

                    continue;
                }
            }

            if (paused)
            {
                await Task.Delay(50, cancellationToken).ConfigureAwait(false);
                continue;
            }

            if (!migratedOnce && latestRadar.TickNumber == migrateAtTick)
            {
                banner = await ToggleWorkerMigrationAsync(server, proxy, cancellationToken).ConfigureAwait(false);
                migratedOnce = true;
            }

            DomainResult<TickExecutionReport> step = await proxy.StepTickAsync(cancellationToken).ConfigureAwait(false);
            if (step.IsFailure)
            {
                break;
            }

            latestRadar = step.Value.RadarSnapshot;
            bool shouldPrintFrame = interactive
                || latestRadar.TickNumber == 1
                || latestRadar.TickNumber == migrateAtTick + 1
                || latestRadar.Status == BattleSessionStatus.Completed;

            if (shouldPrintFrame)
            {
                spectator.RenderFrame(new BattleSpectatorFrame(
                    latestRadar,
                    proxy.CurrentWorkerId,
                    proxy.LastExecutedThreadId,
                    proxy.MigrationGeneration,
                    step.Value.TickEvents,
                    setup.RuleBundle,
                    paused,
                    banner,
                    PlayerNameResolver: _root.ResolvePlayerCallsign,
                    ShowRuleLog: !interactive));
            }

            if (interactive)
            {
                await Task.Delay(160, cancellationToken).ConfigureAwait(false);
            }
        }

        if (interactive)
        {
            _output.WriteLine();
        }

        _output.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"Scenario 1 finished – {initialWorkerId} (T#{initialThreadId}) -> {proxy.CurrentWorkerId} (T#{proxy.LastExecutedThreadId}, Gen {proxy.MigrationGeneration}), Outcome: {latestRadar.Outcome.Status}"));

        return new LiveBattleMigrationSummary(
            latestRadar,
            initialWorkerId,
            initialThreadId,
            proxy.CurrentWorkerId,
            proxy.LastExecutedThreadId,
            proxy.MigrationGeneration);
    }

    public (SectorRadarSnapshot PureCore, SectorRadarSnapshot WithPlugins, int RuleLogEntries) RunOcpPluginsComparison()
    {
        _output.WriteLine("=== Scenario 2: OCP Comparison (Pure BattleCore vs Full RuleBus Plugins, Same Seed) ===");

        const int sharedSeed = 777;
        const int maxTicks = 40;

        AssembledBattleSetup pureSetup = _root.CreateStandardDuelSetup(
            SessionId.New(),
            sharedSeed,
            maxTicks,
            withRulePlugins: false,
            firstBotFactory: static () => new HunterBot(SpaceBattleCompositionRoot.PlasmaTorpedoId),
            secondBotFactory: static () => new SniperBot(SpaceBattleCompositionRoot.PulseLaserId));

        AssembledBattleSetup pluginSetup = _root.CreateStandardDuelSetup(
            SessionId.New(),
            sharedSeed,
            maxTicks,
            withRulePlugins: true,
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
        int logEntries = pluginSetup.RuleBundle?.CaptureLatestSnapshot()?.TotalRuleLogEntries ?? 0;

        _output.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"  Pure BattleCore  (NoOpPipeline): Ticks={pureFinal.TickNumber}, Outcome={pureFinal.Outcome.Status}, Fleet1Alive={pureFinal.Fleets[0].AliveShipCount}, Fleet2Alive={pureFinal.Fleets[1].AliveShipCount}"));
        _output.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"  With RuleBus     (4 plugins)   : Ticks={pluginFinal.TickNumber}, Outcome={pluginFinal.Outcome.Status}, Fleet1Alive={pluginFinal.Fleets[0].AliveShipCount}, Fleet2Alive={pluginFinal.Fleets[1].AliveShipCount}, RuleLogEntries={logEntries}"));

        return (pureFinal, pluginFinal, logEntries);
    }

    public async Task<MiniTournamentSummary> RunEndToEndMiniTournamentAsync(CancellationToken cancellationToken = default)
    {
        _output.WriteLine("=== Scenario 3: End-to-End Mini-Tournament (Context 3 -> Execution -> EventBus -> Context 5) ===");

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

        using BattleExecutionServer server = new(_root.TimeProvider, initialWorkerCount: 2);
        List<BattleSessionCompletedEvent> completedEvents = [];

        for (int index = 0; index < fixtures.Length; index++)
        {
            (int firstIdx, int secondIdx, int seed) = fixtures[index];
            Func<BattleCore.Abstractions.IBotCommandSource> secondFactory = index % 2 == 0
                ? static () => new KiterBot(SpaceBattleCompositionRoot.PulseLaserId)
                : static () => new SniperBot(SpaceBattleCompositionRoot.PlasmaTorpedoId);

            AssembledBattleSetup setup = _root.CreateStandardDuelSetup(
                SessionId.New(),
                seed,
                maxTicks: 45,
                withRulePlugins: true,
                firstPlayerId: players[firstIdx],
                secondPlayerId: players[secondIdx],
                firstBotFactory: static () => new HunterBot(SpaceBattleCompositionRoot.PlasmaTorpedoId),
                secondBotFactory: secondFactory,
                isRated: true);

            using RoutedSessionHandle handle = await _root
                .RegisterRoutedGameAsync(server, setup, cancellationToken: cancellationToken)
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

        // Publish all completed matches concurrently to exercise OrderedLockProfileRepositoryProxy & DeadlockFreeLeaderboardProxy.
        Task[] publishTasks = completedEvents
            .Select(evt => Task.Run(() => _root.EventBus.PublishAsync(evt, cancellationToken), cancellationToken))
            .ToArray();
        await Task.WhenAll(publishTasks).ConfigureAwait(false);

        // Idempotency check: re-publish first match event and confirm it is skipped cleanly.
        int reportsBeforeDuplicate = _root.TournamentConsumer.Reports.Count;
        await _root.EventBus.PublishAsync(completedEvents[0], cancellationToken).ConfigureAwait(false);
        BattleSessionProcessingReport duplicateReport = _root.TournamentConsumer.Reports[reportsBeforeDuplicate];
        int duplicatesSkipped = duplicateReport.Outcome == BattleSessionProcessingOutcome.SkippedDuplicateSession ? 1 : 0;

        // Flow 5.3: Voluntary deactivation of last player (all battles ended -> ActiveBattleChecker reports false).
        PlayerId departingPlayer = players[3];
        DomainResult<PlayerDeactivationReport> deactivation = _root.DeactivationService.RequestDeactivation(departingPlayer);
        if (deactivation.IsSuccess && deactivation.Value.FrozenRating is { } frozen)
        {
            _ = _root.Leaderboard.FreezeDeactivatedPlayer(departingPlayer, frozen, _root.TimeProvider.GetUtcNow());
        }

        LeaderboardSnapshot top100 = _root.Leaderboard.GetTop100Snapshot();
        _output.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"  Matches published: {completedEvents.Count} | Duplicate event skipped: {duplicatesSkipped} | Deactivated: {_root.ResolvePlayerCallsign(departingPlayer)} ({deactivation.Value.Status})"));
        _output.WriteLine("  Top-100 Leaderboard Snapshot:");
        for (int i = 0; i < top100.Entries.Length; i++)
        {
            LeaderboardEntry entry = top100.Entries[i];
            string frozenMark = entry.IsDeactivated ? " [FROZEN]" : string.Empty;
            _output.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"    #{entry.Rank} {_root.ResolvePlayerCallsign(entry.PlayerId),-16} Rating={entry.Rating.Value}{frozenMark}"));
        }

        // Flow 5.4: Season closure with immutable final standings Memento.
        SeasonFinalStandings standings = _root.Leaderboard
            .CloseSeason(_root.SeasonId, _root.TimeProvider.GetUtcNow())
            .Value;
        string championLabel = standings.Standings.Length > 0
            ? _root.ResolvePlayerCallsign(standings.Standings[0].PlayerId)
            : "(none)";
        _output.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"  Season '{standings.SeasonId.Value}' CLOSED – Champion: {championLabel}, Exported Snapshots: {_root.AnalyticsExporter.ExportedSnapshots.Count}"));

        return new MiniTournamentSummary(
            completedEvents.Count,
            duplicatesSkipped,
            top100,
            deactivation.Value,
            standings);
    }

    public async Task<(SectorRadarSnapshot ReferenceFinal, SectorRadarSnapshot RestoredFinal, int SnapshotJsonLength)>
        RunJsonSnapshotAndRestoreDemoAsync(
            bool withRulePlugins = true,
            CancellationToken cancellationToken = default)
    {
        _output.WriteLine("=== Scenario 4: Live JSON Snapshot -> Graceful Shutdown -> Deterministic Restore (LEC05) ===");

        const int seed = 9001;
        const int maxTicks = 24;
        const int splitTick = 10;
        SessionId sessionId = SessionId.New();

        // Reference uninterrupted battle
        AssembledBattleSetup referenceSetup = _root.CreateStandardDuelSetup(
            sessionId,
            seed,
            maxTicks,
            withRulePlugins,
            firstBotFactory: static () => new HunterBot(SpaceBattleCompositionRoot.PlasmaTorpedoId),
            secondBotFactory: static () => new SniperBot(SpaceBattleCompositionRoot.PulseLaserId));
        _ = referenceSetup.FleetCommandSources[referenceSetup.FirstFleetId]
            .TryEnqueueCommand(LaunchMissileCommand.Create(referenceSetup.FirstFlagshipId, SpaceBattleCompositionRoot.PlasmaTorpedoId).Value);
        while (referenceSetup.Session.Status == BattleSessionStatus.Running)
        {
            _ = referenceSetup.Session.StepTick();
        }

        SectorRadarSnapshot referenceFinal = referenceSetup.Session.CaptureRadarSnapshot();

        // Live server run routed through BattleEndpointGateway and interrupted at splitTick
        ServerExecutionSnapshot capturedSnapshot;
        using (BattleExecutionServer server = new(_root.TimeProvider, initialWorkerCount: 2))
        {
            BattleEndpointGateway endpoint = _root.CreateEndpointGateway(server);
            AssembledBattleSetup liveSetup = _root.CreateStandardDuelSetup(
                sessionId,
                seed,
                maxTicks,
                withRulePlugins,
                firstBotFactory: static () => new HunterBot(SpaceBattleCompositionRoot.PlasmaTorpedoId),
                secondBotFactory: static () => new SniperBot(SpaceBattleCompositionRoot.PulseLaserId));

            using RoutedSessionHandle handle = await _root
                .RegisterRoutedGameAsync(server, liveSetup, preferredWorkerId: "worker-1", cancellationToken)
                .ConfigureAwait(false);

            DomainResult submitRes = endpoint.SubmitUserMessage(
                "demo-client",
                sessionId,
                new SubmitFleetCommandMessage(
                    liveSetup.FirstFleetId,
                    LaunchMissileCommand.Create(liveSetup.FirstFlagshipId, SpaceBattleCompositionRoot.PlasmaTorpedoId).Value));
            if (submitRes.IsFailure)
            {
                throw new InvalidOperationException($"Endpoint failed to submit command: {submitRes.Error.Message}");
            }

            // Wait until the queued SubmitFleetCommandMessage is processed before stepping splitTick ticks.
            _ = await handle.Proxy.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);

            for (int tick = 0; tick < splitTick; tick++)
            {
                _ = await handle.Proxy.StepTickAsync(cancellationToken).ConfigureAwait(false);
            }

            capturedSnapshot = await endpoint
                .ExecuteGracefulShutdownAndSnapshotAsync(cancellationToken)
                .ConfigureAwait(false);
        }

        string json = JsonSerializer.Serialize(capturedSnapshot);
        ServerExecutionSnapshot deserialized = JsonSerializer.Deserialize<ServerExecutionSnapshot>(json)
            ?? throw new InvalidOperationException("Failed to deserialize server execution snapshot.");

        // Restore into a brand-new server instance using IoC-resolved restorer strategy (LEC05)
        Func<GameExecutionSnapshot, RestoredBattleSessionRegistration> restorer = _root.ResolveSnapshotRestorer();
        using BattleExecutionServer restoredServer = await BattleExecutionServer
            .RestoreFromSnapshotAsync(deserialized, restorer, _root.TimeProvider, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        if (!restoredServer.TryGetSessionRunner(sessionId, out IBattleSessionRunner? restoredRunner))
        {
            throw new InvalidOperationException("Restored session was not registered on the restored server.");
        }

        SectorRadarSnapshot restoredRadar = await restoredRunner.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
        while (restoredRadar.Status == BattleSessionStatus.Running)
        {
            DomainResult<TickExecutionReport> step = await restoredRunner.StepTickAsync(cancellationToken).ConfigureAwait(false);
            if (step.IsFailure)
            {
                break;
            }

            restoredRadar = step.Value.RadarSnapshot;
        }

        string refJson = JsonSerializer.Serialize(referenceFinal);
        string restoredJson = JsonSerializer.Serialize(restoredRadar);
        bool identical = string.Equals(refJson, restoredJson, StringComparison.Ordinal);

        _output.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"  Snapshot JSON size: {json.Length} bytes | Interrupted at tick {splitTick} -> Resumed to tick {restoredRadar.TickNumber} | Bit-Exact Replay Match: {identical}"));

        return (referenceFinal, restoredRadar, json.Length);
    }

    public async Task RunInteractiveHumanVsBotConsoleAsync(CancellationToken cancellationToken = default)
    {
        const string controlsHint =
            "[W/Ц/↑] Move [A/Ф/←] Left [D/В/→] Right [Space/А] Fire [M/Ь] Thread [Q/Й] Quit";

        int seed = 555;
        while (!cancellationToken.IsCancellationRequested)
        {
            using BattleExecutionServer server = new(_root.TimeProvider, initialWorkerCount: 2);
            KeyboardBotCommandSource keyboardBot = new(SpaceBattleCompositionRoot.PlasmaTorpedoId);
            AssembledBattleSetup setup = _root.CreateSingleShipDuelSetup(
                SessionId.New(),
                seed,
                maxTicks: 120,
                withRulePlugins: true,
                firstBotFactory: () => keyboardBot,
                secondBotFactory: static () => new KiterBot(SpaceBattleCompositionRoot.PulseLaserId),
                firstPlayerId: _root.CreateNamedPlayerId("YOU"),
                secondPlayerId: _root.CreateNamedPlayerId("AI-Rival"));

            using RoutedSessionHandle handle = await _root
                .RegisterRoutedGameAsync(server, setup, preferredWorkerId: "worker-1", cancellationToken)
                .ConfigureAwait(false);
            BattleSessionExecutionProxy proxy = handle.Proxy;

            using ConsoleBattleSpectator spectator = new(_output, clearBeforeRender: true);
            spectator.ResetScreen();
            string banner = "Console Duel (EN/RU) – Press W/A/D/Space or Ц/Ф/В/А (or --web for 60 FPS)!";
            SectorRadarSnapshot radar = await proxy.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);

            spectator.RenderFrame(new BattleSpectatorFrame(
                radar,
                proxy.CurrentWorkerId,
                proxy.LastExecutedThreadId,
                proxy.MigrationGeneration,
                [],
                setup.RuleBundle,
                IsPaused: false,
                banner,
                controlsHint,
                _root.ResolvePlayerCallsign,
                ShowRuleLog: false));

            bool quitRequested = false;
            DateTimeOffset nextAllowedStepUtc = _root.TimeProvider.GetUtcNow();

            while (radar.Status == BattleSessionStatus.Running && !cancellationToken.IsCancellationRequested)
            {
                if (Console.IsInputRedirected)
                {
                    return;
                }

                ConsoleKeyInfo key = Console.ReadKey(intercept: true);
                // Drain buffered key-repeat backlog so holding a key never races ahead of the player.
                while (Console.KeyAvailable)
                {
                    key = Console.ReadKey(intercept: true);
                }

                char lowerChar = char.ToLowerInvariant(key.KeyChar);
                if (key.Key == ConsoleKey.Q || key.Key == ConsoleKey.Escape || lowerChar == 'й' || lowerChar == 'q')
                {
                    quitRequested = true;
                    break;
                }

                if (key.Key == ConsoleKey.M || lowerChar == 'ь' || lowerChar == 'm')
                {
                    banner = await ToggleWorkerMigrationAsync(server, proxy, cancellationToken).ConfigureAwait(false);
                    spectator.RenderFrame(new BattleSpectatorFrame(
                        radar,
                        proxy.CurrentWorkerId,
                        proxy.LastExecutedThreadId,
                        proxy.MigrationGeneration,
                        [],
                        setup.RuleBundle,
                        IsPaused: false,
                        banner,
                        controlsHint,
                        _root.ResolvePlayerCallsign,
                        ShowRuleLog: false));
                    continue;
                }

                if (!keyboardBot.TryHandleKey(key))
                {
                    continue;
                }

                DateTimeOffset nowUtc = _root.TimeProvider.GetUtcNow();
                if (nowUtc < nextAllowedStepUtc)
                {
                    await Task.Delay(nextAllowedStepUtc - nowUtc, cancellationToken).ConfigureAwait(false);
                }

                DomainResult<TickExecutionReport> step = await proxy.StepTickAsync(cancellationToken).ConfigureAwait(false);
                if (step.IsFailure)
                {
                    break;
                }

                nextAllowedStepUtc = _root.TimeProvider.GetUtcNow().AddMilliseconds(90);
                radar = step.Value.RadarSnapshot;
                banner = BuildTurnSummaryBanner(step.Value, setup.FirstPlayerId);

                spectator.RenderFrame(new BattleSpectatorFrame(
                    radar,
                    proxy.CurrentWorkerId,
                    proxy.LastExecutedThreadId,
                    proxy.MigrationGeneration,
                    step.Value.TickEvents,
                    setup.RuleBundle,
                    IsPaused: false,
                    banner,
                    controlsHint,
                    _root.ResolvePlayerCallsign,
                    ShowRuleLog: false));
            }

            if (quitRequested || Console.IsInputRedirected)
            {
                break;
            }

            string outcomeTitle = radar.Outcome.WinnerPlayerId == setup.FirstPlayerId
                ? "VICTORY!"
                : radar.Outcome.WinnerPlayerId == setup.SecondPlayerId
                    ? "DEFEAT!"
                    : "DRAW!";

            _output.WriteLine();
            _output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  *** {outcomeTitle} (Ticks: {radar.TickNumber}) – [R/К] Restart | any key Exit ***"));
            ConsoleKeyInfo afterKey = Console.ReadKey(intercept: true);
            char afterLower = char.ToLowerInvariant(afterKey.KeyChar);
            if (afterKey.Key != ConsoleKey.R && afterLower != 'к' && afterLower != 'r')
            {
                break;
            }

            seed++;
        }
    }

    public async Task RunPlayableWebCanvasServerAsync(int port = 0, CancellationToken cancellationToken = default)
    {
        WebCanvasBattleHost? host = null;
        try
        {
            host = new WebCanvasBattleHost(_root, port);
            await host.StartAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (HttpListenerException) when (port != 0)
        {
            host?.Dispose();
            // Fall back cleanly to an ephemeral free loopback port if requested port is busy.
            host = new WebCanvasBattleHost(_root, port: 0);
            await host.StartAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            host?.Dispose();
            throw;
        }

        using (host)
        {
            _output.WriteLine("=== Space Battle – Real-Time 60 FPS HTML5 Canvas Arena ===");
            _output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  Open in Browser or VS Code Simple Browser: {host.BaseUri}"));
            _output.WriteLine("  Press [Enter] or [Ctrl+C] to stop the web server.");

            try
            {
                if (Console.IsInputRedirected)
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    while (!cancellationToken.IsCancellationRequested)
                    {
                        if (Console.KeyAvailable)
                        {
                            ConsoleKeyInfo key = Console.ReadKey(intercept: true);
                            if (key.Key == ConsoleKey.Enter || key.Key == ConsoleKey.Escape)
                            {
                                break;
                            }
                        }

                        await Task.Delay(50, cancellationToken).ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Clean Ctrl+C shutdown.
            }

            await host.StopAsync().ConfigureAwait(false);
        }
    }

    private static string BuildTurnSummaryBanner(TickExecutionReport report, PlayerId humanPlayerId)
    {
        int hits = report.TickEvents.OfType<ShipDamagedEvent>().Count();
        int launched = report.TickEvents.OfType<MissileLaunchedEvent>().Count();

        if (report.RadarSnapshot.Status != BattleSessionStatus.Running)
        {
            string finish = report.Outcome.WinnerPlayerId == humanPlayerId
                ? "VICTORY"
                : report.Outcome.WinnerPlayerId is null
                    ? "DRAW"
                    : "DEFEAT";
            return string.Create(CultureInfo.InvariantCulture, $"Battle finished: {finish} | Hits: {hits}");
        }

        string? notice = null;
        for (int i = 0; i < report.TickEvents.Count; i++)
        {
            if (report.TickEvents[i] is BattleCommandBlockedEvent blocked)
            {
                notice = string.Create(CultureInfo.InvariantCulture, $"BLOCKED[{blocked.ErrorCode}]: {blocked.Reason}");
                break;
            }

            if (report.TickEvents[i] is BattleCommandRejectedEvent rejected)
            {
                notice = string.Create(CultureInfo.InvariantCulture, $"REJECTED[{rejected.ErrorCode}]: {rejected.Reason}");
                break;
            }
        }

        string baseSummary = string.Create(
            CultureInfo.InvariantCulture,
            $"Tick {report.TickNumber} | Fired: {launched} | Hits: {hits} | Missiles: {report.RadarSnapshot.ActiveMissiles.Count}");
        return notice is null ? baseSummary : $"{baseSummary} | {notice}";
    }

    private static async Task<string> ToggleWorkerMigrationAsync(
        BattleExecutionServer server,
        BattleSessionExecutionProxy proxy,
        CancellationToken cancellationToken)
    {
        string nextWorkerId = string.Equals(proxy.CurrentWorkerId, "worker-1", StringComparison.Ordinal)
            ? "worker-2"
            : "worker-1";
        BattleWorker target = server.GetWorker(nextWorkerId);
        DomainResult<BattleSessionMigratedEvent> migration = await proxy
            .MigrateToAsync(target, cancellationToken)
            .ConfigureAwait(false);

        return migration.IsSuccess
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"MIGRATED {migration.Value.FromWorkerId} (T#{migration.Value.FromThreadId}) -> {migration.Value.ToWorkerId} (T#{migration.Value.ToThreadId}) at tick {migration.Value.AtTick}!")
            : $"Migration failed: {migration.Error.Message}";
    }
}
