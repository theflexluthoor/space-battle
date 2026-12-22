using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

using SpaceBattle.App.Bots;
using SpaceBattle.App.Composition;
using SpaceBattle.App.Demo;
using SpaceBattle.App.Endpoint;
using SpaceBattle.App.Presentation;
using SpaceBattle.BattleCore.Commands;
using SpaceBattle.BattleCore.Execution;
using SpaceBattle.BattleCore.Session;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;
using SpaceBattle.Rules.Scoping;
using SpaceBattle.Tournament.Leaderboard;
using SpaceBattle.Tournament.Profiles;

namespace SpaceBattle.Architecture.Tests;

public sealed class EndToEndIntegrationTests
{
    [Fact]
    public void CompositionRoot_ShouldResolveScopedDependenciesDeterministicallyAndHideRoutingAndRestorerBehindIoC()
    {
        ManualTimeProvider clock = new(new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero));
        using SpaceBattleCompositionRoot root1 = new(clock, SeasonId.Create("2026-S1"));
        using SpaceBattleCompositionRoot root2 = new(clock, SeasonId.Create("2026-S1"));

        // Deterministic cross-instance PlayerId derivation (SHA-256 based, never process-randomized)
        Assert.Equal(root1.CreateNamedPlayerId("ace-vega"), root2.CreateNamedPlayerId("ace-vega"));

        SessionId sessionId = SessionId.New();
        DictionaryRuleScope sessionScope = root1.CreateSessionScope(sessionId);
        sessionScope.Register("Session.Tag", _ => "custom-tag");

        IRuleScope previous = root1.Container.SetCurrentScope(sessionScope);
        try
        {
            DomainResult<string> tag = root1.Container.Resolve<string>("Session.Tag");
            Assert.True(tag.IsSuccess);
            Assert.Equal("custom-tag", tag.Value);

            DomainResult<ISessionQueueWriterResolver> router =
                root1.Container.Resolve<ISessionQueueWriterResolver>(BattleEndpointGateway.QueueResolverIoCKey);
            Assert.True(router.IsSuccess);
            Assert.Same(root1.SessionRouter, router.Value);

            DomainResult<ISeasonLeaderboard> leaderboard =
                root1.Container.Resolve<ISeasonLeaderboard>(SpaceBattleCompositionRoot.LeaderboardIoCKey);
            Assert.True(leaderboard.IsSuccess);
            Assert.Same(root1.Leaderboard, leaderboard.Value);

            Func<GameExecutionSnapshot, RestoredBattleSessionRegistration> restorer = root1.ResolveSnapshotRestorer();
            Assert.NotNull(restorer);
        }
        finally
        {
            _ = root1.Container.SetCurrentScope(previous);
        }
    }

    [Fact]
    public async Task EndpointGateway_ShouldEnforceO1RoutingRateLimitingCleanupActiveTrackingAndGracefulShutdown()
    {
        ManualTimeProvider clock = new(new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero));
        using SpaceBattleCompositionRoot root = new(clock, endpointRateLimitPerSecond: 3);
        using BattleExecutionServer server = new(clock, initialWorkerCount: 2);
        BattleEndpointGateway endpoint = root.CreateEndpointGateway(server);

        SessionId sessionId = SessionId.New();
        AssembledBattleSetup setup = root.CreateStandardDuelSetup(
            sessionId,
            seed: 101,
            maxTicks: 20,
            withRulePlugins: true);

        using (RoutedSessionHandle handle = await root.RegisterRoutedGameAsync(server, setup, preferredWorkerId: "worker-1"))
        {
            // ActiveBattleChecker and SessionRouter are live while routed session is active
            Assert.True(root.ActiveBattleChecker.HasActiveBattle(setup.FirstPlayerId));
            Assert.True(root.ActiveBattleChecker.HasActiveBattle(setup.SecondPlayerId));
            Assert.Equal(1, root.SessionRouter.RouteCount);

            // Unrouted session rejected cleanly with SessionRouteNotFound (not masked IoC error)
            DomainResult unknown = endpoint.SubmitUserMessage("client-probe", SessionId.New(), new AdvanceTickMessage());
            Assert.True(unknown.IsFailure);
            Assert.Equal("Endpoint.SessionRouteNotFound", unknown.Error.Code);

            // Rate limiting: 3 accepted, 4th rejected in same 1-second window
            for (int i = 0; i < 3; i++)
            {
                DomainResult ok = endpoint.SubmitUserMessage("client-a", sessionId, new AdvanceTickMessage());
                Assert.True(ok.IsSuccess);
            }

            DomainResult throttled = endpoint.SubmitUserMessage("client-a", sessionId, new AdvanceTickMessage());
            Assert.True(throttled.IsFailure);
            Assert.Equal("Endpoint.RateLimitExceeded", throttled.Error.Code);

            // Advance clock past sliding window -> quota refills deterministically
            clock.Advance(TimeSpan.FromSeconds(2));
            DomainResult afterWindow = endpoint.SubmitUserMessage("client-a", sessionId, new AdvanceTickMessage());
            Assert.True(afterWindow.IsSuccess);

            // Wait for worker round-robin quantum to drain all 4 routed AdvanceTickMessages
            SectorRadarSnapshot progressed = await handle.Proxy.GetSnapshotAsync();
            for (int attempt = 0; attempt < 50 && progressed.TickNumber < 4; attempt++)
            {
                await Task.Delay(10);
                progressed = await handle.Proxy.GetSnapshotAsync();
            }

            Assert.True(progressed.TickNumber >= 4);

            // Control-plane graceful shutdown drops subsequent user messages while capturing JSON snapshot
            ServerExecutionSnapshot snapshot = await endpoint.ExecuteGracefulShutdownAndSnapshotAsync();
            Assert.False(endpoint.IsAcceptingUserMessages);
            Assert.Single(snapshot.Games);

            DomainResult rejectedAfterShutdown = endpoint.SubmitUserMessage("client-b", sessionId, new AdvanceTickMessage());
            Assert.True(rejectedAfterShutdown.IsFailure);
            Assert.Equal("Endpoint.ShuttingDown", rejectedAfterShutdown.Error.Code);
        }

        // Handle disposal cleans up route & marks battles ended
        Assert.Equal(0, root.SessionRouter.RouteCount);
        Assert.False(root.ActiveBattleChecker.HasActiveBattle(setup.FirstPlayerId));
        Assert.False(root.ActiveBattleChecker.HasActiveBattle(setup.SecondPlayerId));

        EndpointMetricsSnapshot metrics = endpoint.CaptureMetrics();
        Assert.Equal(4, metrics.AcceptedUserMessages);
        Assert.Equal(1, metrics.RejectedRateLimited);
        Assert.Equal(1, metrics.RejectedShuttingDown);
        Assert.Equal(1, metrics.RejectedUnrouted);
        Assert.Equal(1, metrics.ControlCommandsProcessed);

        // Missing IoC router registration returns RouterResolutionFailed (distinct from SessionRouteNotFound)
        using ScopedRuleContainer emptyContainer = new(new DictionaryRuleScope("EmptyScope"));
        using BattleExecutionServer secondServer = new(clock, initialWorkerCount: 1);
        BattleEndpointGateway brokenGateway = new(
            emptyContainer,
            new SlidingWindowRateLimiter(10, TimeSpan.FromSeconds(1), clock),
            new BattleExecutionServerShutdownAdapter(secondServer));
        DomainResult brokenRes = brokenGateway.SubmitUserMessage("client-x", SessionId.New(), new AdvanceTickMessage());
        Assert.True(brokenRes.IsFailure);
        Assert.Equal("Endpoint.RouterResolutionFailed", brokenRes.Error.Code);
    }

    [Fact]
    public async Task EndpointGateway_SyntheticMultiSessionLoadTest_ShouldRouteAndExecuteMessagesWithoutDeadlock()
    {
        ManualTimeProvider clock = new(new DateTimeOffset(2026, 12, 17, 13, 0, 0, TimeSpan.Zero));
        using SpaceBattleCompositionRoot root = new(clock, endpointRateLimitPerSecond: 10_000);
        using BattleExecutionServer server = new(clock, initialWorkerCount: 3);
        BattleEndpointGateway endpoint = root.CreateEndpointGateway(server);

        const int sessionCount = 6;
        const int messagesPerSession = 200;
        SessionId[] sessions = new SessionId[sessionCount];
        AssembledBattleSetup[] setups = new AssembledBattleSetup[sessionCount];
        RoutedSessionHandle[] handles = new RoutedSessionHandle[sessionCount];

        try
        {
            for (int i = 0; i < sessionCount; i++)
            {
                sessions[i] = SessionId.New();
                setups[i] = root.CreateStandardDuelSetup(sessions[i], seed: 200 + i, maxTicks: 300, withRulePlugins: false);
                handles[i] = await root.RegisterRoutedGameAsync(server, setups[i]);
            }

            Task[] loadTasks = new Task[sessionCount];
            for (int s = 0; s < sessionCount; s++)
            {
                int idx = s;
                loadTasks[s] = Task.Run(() =>
                {
                    string clientKey = string.Create(CultureInfo.InvariantCulture, $"load-client-{idx}");
                    MoveShipCommand cmd = MoveShipCommand.Create(setups[idx].FirstFlagshipId).Value;
                    for (int m = 0; m < messagesPerSession; m++)
                    {
                        DomainResult res = endpoint.SubmitUserMessage(
                            clientKey,
                            sessions[idx],
                            new SubmitFleetCommandMessage(setups[idx].FirstFleetId, cmd));
                        Assert.True(res.IsSuccess);
                    }

                    DomainResult tickRes = endpoint.SubmitUserMessage(clientKey, sessions[idx], new AdvanceTickMessage());
                    Assert.True(tickRes.IsSuccess);
                });
            }

            await Task.WhenAll(loadTasks).WaitAsync(TimeSpan.FromSeconds(10));

            // Verify workers actually processed routed messages across all sessions (wait for round-robin quanta)
            for (int i = 0; i < sessionCount; i++)
            {
                SectorRadarSnapshot snap = await handles[i].Proxy.GetSnapshotAsync().WaitAsync(TimeSpan.FromSeconds(5));
                for (int attempt = 0; attempt < 50 && snap.TickNumber < 1; attempt++)
                {
                    await Task.Delay(10);
                    snap = await handles[i].Proxy.GetSnapshotAsync().WaitAsync(TimeSpan.FromSeconds(5));
                }

                Assert.True(snap.TickNumber >= 1);
            }

            EndpointMetricsSnapshot metrics = endpoint.CaptureMetrics();
            Assert.Equal(sessionCount * (messagesPerSession + 1), metrics.AcceptedUserMessages);
            Assert.Equal(0, metrics.RejectedRateLimited);
        }
        finally
        {
            for (int i = 0; i < handles.Length; i++)
            {
                handles[i]?.Dispose();
            }
        }
    }

    [Fact]
    public async Task EndToEndDemoScenarios_ShouldVerifyMigrationOcpMiniTournamentAndFullJsonSnapshotReplay()
    {
        ManualTimeProvider clock = new(new DateTimeOffset(2026, 12, 17, 14, 0, 0, TimeSpan.Zero));
        using SpaceBattleCompositionRoot root = new(clock, SeasonId.Create("2026-E2E"));
        using StringWriter logSink = new();
        TournamentDemoFacade facade = new(root, logSink);

        // Scenario 1: Live 2D Bot vs Bot with proven live thread & worker migration
        LiveBattleMigrationSummary migrationSummary = await facade.RunLiveBotBattleWithMigrationAsync(
            interactive: false,
            maxDemoTicks: 24);
        Assert.Equal("worker-1", migrationSummary.InitialWorkerId);
        Assert.Equal("worker-2", migrationSummary.FinalWorkerId);
        Assert.NotEqual(migrationSummary.InitialThreadId, migrationSummary.FinalThreadId);
        Assert.True(migrationSummary.FinalGeneration >= 1);
        Assert.True(migrationSummary.FinalRadar.TickNumber >= 10);

        // Scenario 2: OCP comparison (same seed pure BattleCore vs RuleBus plugins produces observable rule delta)
        (SectorRadarSnapshot pureFinal, SectorRadarSnapshot pluginFinal, int ruleLogEntries) =
            facade.RunOcpPluginsComparison();
        Assert.True(ruleLogEntries > 0);
        Assert.NotEqual(JsonSerializer.Serialize(pureFinal), JsonSerializer.Serialize(pluginFinal));

        // Scenario 3: End-to-End mini-tournament via ExecutionServer -> EventBus -> Tournament
        MiniTournamentSummary tournament = await facade.RunEndToEndMiniTournamentAsync();
        Assert.Equal(6, tournament.MatchesExecuted);
        Assert.Equal(1, tournament.DuplicateEventsSkipped);
        Assert.Equal(4, tournament.Top100BeforeClosure.TotalPlayers);
        Assert.Equal(PlayerProfileStatus.Deactivated, tournament.DeactivationReport.Status);
        Assert.Equal(SeasonId.Create("2026-E2E"), tournament.FinalStandings.SeasonId);
        Assert.Equal(4, tournament.FinalStandings.Standings.Length);
        Assert.Contains(
            root.LeaderboardEventSink.PublishedEvents.OfType<SeasonClosedEvent>(),
            static e => e.SeasonId == SeasonId.Create("2026-E2E"));
        Assert.Equal(SeasonStatus.Closed, root.Leaderboard.Status);

        // Scenario 4: Live JSON snapshot -> Graceful shutdown -> Restore -> Full SectorRadarSnapshot JSON bit-exact match
        // Verified BOTH with full RuleBus plugins AND with pure BattleCore (withRulePlugins: false)
        (SectorRadarSnapshot refWithRules, SectorRadarSnapshot restoredWithRules, int jsonLenWithRules) =
            await facade.RunJsonSnapshotAndRestoreDemoAsync(withRulePlugins: true);
        Assert.True(jsonLenWithRules > 100);
        Assert.Equal(JsonSerializer.Serialize(refWithRules), JsonSerializer.Serialize(restoredWithRules));

        (SectorRadarSnapshot refPure, SectorRadarSnapshot restoredPure, int jsonLenPure) =
            await facade.RunJsonSnapshotAndRestoreDemoAsync(withRulePlugins: false);
        Assert.True(jsonLenPure > 100);
        Assert.Equal(JsonSerializer.Serialize(refPure), JsonSerializer.Serialize(restoredPure));

        // Keyboard adapter LSP + RU/EN layout check
        KeyboardBotCommandSource keyboard = new(SpaceBattleCompositionRoot.PlasmaTorpedoId);
        Assert.True(keyboard.TryHandleKey(ConsoleKey.W));
        Assert.True(keyboard.TryHandleKey(ConsoleKey.Spacebar));
        Assert.True(keyboard.TryHandleKey(new ConsoleKeyInfo('ц', ConsoleKey.None, false, false, false)));
        Assert.True(keyboard.TryHandleKey(new ConsoleKeyInfo('а', ConsoleKey.None, false, false, false)));
        Assert.False(keyboard.TryHandleKey(ConsoleKey.Z));
        Assert.False(keyboard.TryHandleKey(new ConsoleKeyInfo('я', ConsoleKey.None, false, false, false)));
    }

    [Fact]
    public async Task WebCanvasBattleHost_ShouldStreamSseExecuteRealTimeMacroCommandsAndMigrateThreadLive()
    {
        using SpaceBattleCompositionRoot root = new();
        using WebCanvasBattleHost host = new(root, port: 0);
        await host.StartAsync();

        try
        {
            using HttpClient http = new() { BaseAddress = host.BaseUri };

            // 1. HTML5 Canvas page
            HttpResponseMessage htmlResponse = await http.GetAsync(new Uri("/", UriKind.Relative));
            Assert.Equal(HttpStatusCode.OK, htmlResponse.StatusCode);
            string html = await htmlResponse.Content.ReadAsStringAsync();
            Assert.Contains("<canvas", html, StringComparison.OrdinalIgnoreCase);

            // 2. Initial state at tick 0 on worker-1 (all entity IDs must be strictly unique 32-char GUIDs)
            string initialStateJson = await http.GetStringAsync(new Uri("/api/state", UriKind.Relative));
            int tickBefore;
            double xBefore;
            double angleBefore;
            string initialSessionId;
            using (JsonDocument doc = JsonDocument.Parse(initialStateJson))
            {
                Assert.Equal("worker-1", doc.RootElement.GetProperty("workerId").GetString());
                initialSessionId = doc.RootElement.GetProperty("sessionId").GetString()!;
                Assert.Equal(32, initialSessionId.Length);
                Assert.Equal(SpaceBattleCompositionRoot.RealTimeArenaBounds.Width, doc.RootElement.GetProperty("bounds").GetProperty("width").GetDouble());
                Assert.Equal(SpaceBattleCompositionRoot.RealTimeArenaBounds.Height, doc.RootElement.GetProperty("bounds").GetProperty("height").GetDouble());
                AssertUniqueFullEntityIds(doc.RootElement);
                Assert.True(doc.RootElement.GetProperty("rulesEnabled").GetBoolean());
                Assert.Equal(5, doc.RootElement.GetProperty("activePlugins").GetArrayLength());
                Assert.Equal(2, doc.RootElement.GetProperty("refuelers").GetArrayLength());
                tickBefore = doc.RootElement.GetProperty("tick").GetInt32();
                JsonElement playerShip = doc.RootElement.GetProperty("ships")[0];
                Assert.True(playerShip.GetProperty("fuelCap").GetInt32() > 0);
                Assert.True(playerShip.GetProperty("ammoCap").GetInt32() > 0);
                xBefore = playerShip.GetProperty("x").GetDouble();
                angleBefore = playerShip.GetProperty("angleRad").GetDouble();
            }

            // 3. SSE /api/stream delivers initial valid JSON frame
            using (CancellationTokenSource sseCts = new(TimeSpan.FromSeconds(5)))
            {
                using HttpResponseMessage sseResp = await http.GetAsync(
                    new Uri("/api/stream", UriKind.Relative),
                    HttpCompletionOption.ResponseHeadersRead,
                    sseCts.Token);
                Assert.Equal(HttpStatusCode.OK, sseResp.StatusCode);
                await using Stream stream = await sseResp.Content.ReadAsStreamAsync(sseCts.Token);
                using StreamReader reader = new(stream);
                string? sseLine = await reader.ReadLineAsync(sseCts.Token);
                Assert.NotNull(sseLine);
                Assert.StartsWith("data: ", sseLine, StringComparison.Ordinal);
                using JsonDocument sseDoc = JsonDocument.Parse(sseLine["data: ".Length..]);
                Assert.True(sseDoc.RootElement.TryGetProperty("ships", out _));
            }

            // 4. Simultaneous real-time input (thrust + left + fire -> MacroBattleCommand + independent fire)
            HttpResponseMessage inputRes = await http.PostAsync(
                new Uri("/api/input?thrust=1&left=1&right=0&fire=1&client=e2e&seq=10", UriKind.Relative),
                content: null);
            Assert.Equal(HttpStatusCode.OK, inputRes.StatusCode);

            // Stale out-of-order seq=9 must be ignored and must not cancel active seq=10 intent
            HttpResponseMessage staleRes = await http.PostAsync(
                new Uri("/api/input?thrust=0&left=0&right=0&fire=0&client=e2e&seq=9", UriKind.Relative),
                content: null);
            Assert.Equal(HttpStatusCode.OK, staleRes.StatusCode);

            // Pause and step deterministically to assert combined turn + move + fire and unique IDs
            _ = await http.PostAsync(new Uri("/api/control?op=step", UriKind.Relative), content: null);

            string afterInputJson = await http.GetStringAsync(new Uri("/api/state", UriKind.Relative));
            using (JsonDocument afterDoc = JsonDocument.Parse(afterInputJson))
            {
                Assert.True(afterDoc.RootElement.GetProperty("tick").GetInt32() > tickBefore);
                AssertUniqueFullEntityIds(afterDoc.RootElement);
                JsonElement playerShip = afterDoc.RootElement.GetProperty("ships")[0];
                Assert.NotEqual(xBefore, playerShip.GetProperty("x").GetDouble());
                Assert.NotEqual(angleBefore, playerShip.GetProperty("angleRad").GetDouble());
                Assert.True(afterDoc.RootElement.GetProperty("missiles").GetArrayLength() >= 1);
                Assert.True(afterDoc.RootElement.GetProperty("ruleLogs").GetArrayLength() > 0);
            }

            // 5. Live thread migration worker-1 -> worker-2
            HttpResponseMessage migrateResponse = await http.PostAsync(new Uri("/api/migrate", UriKind.Relative), content: null);
            Assert.Equal(HttpStatusCode.OK, migrateResponse.StatusCode);
            string migrateJson = await migrateResponse.Content.ReadAsStringAsync();
            using (JsonDocument mDoc = JsonDocument.Parse(migrateJson))
            {
                Assert.True(mDoc.RootElement.GetProperty("ok").GetBoolean());
                Assert.Equal("worker-2", mDoc.RootElement.GetProperty("toWorker").GetString());
                Assert.NotEqual(
                    mDoc.RootElement.GetProperty("fromThreadId").GetInt32(),
                    mDoc.RootElement.GetProperty("toThreadId").GetInt32());
            }

            // 5.5 Toggle RuleBus OFF -> plugin journal, active plugins, fuel/ammo bars, refuelers & meteorites must all be disabled
            HttpResponseMessage rulesOffResp = await http.PostAsync(new Uri("/api/restart?mode=human&rules=off", UriKind.Relative), content: null);
            Assert.Equal(HttpStatusCode.OK, rulesOffResp.StatusCode);
            _ = await http.PostAsync(new Uri("/api/control?op=step", UriKind.Relative), content: null);
            string rulesOffStateJson = await http.GetStringAsync(new Uri("/api/state", UriKind.Relative));
            using (JsonDocument offDoc = JsonDocument.Parse(rulesOffStateJson))
            {
                Assert.False(offDoc.RootElement.GetProperty("rulesEnabled").GetBoolean());
                Assert.Equal(0, offDoc.RootElement.GetProperty("activePlugins").GetArrayLength());
                Assert.Equal(0, offDoc.RootElement.GetProperty("ruleLogs").GetArrayLength());
                Assert.Equal(0, offDoc.RootElement.GetProperty("refuelers").GetArrayLength());
                Assert.Equal(0, offDoc.RootElement.GetProperty("meteorites").GetArrayLength());
                foreach (JsonElement ship in offDoc.RootElement.GetProperty("ships").EnumerateArray())
                {
                    Assert.Equal(0, ship.GetProperty("fuelCap").GetInt32());
                    Assert.Equal(0, ship.GetProperty("ammoCap").GetInt32());
                }
            }

            // 6. Restart into 2x2 spectator bot mode with RuleBus ON and step until multiple missiles & meteorites coexist with unique IDs
            HttpResponseMessage restartResp = await http.PostAsync(new Uri("/api/restart?mode=bots&rules=on", UriKind.Relative), content: null);
            Assert.Equal(HttpStatusCode.OK, restartResp.StatusCode);

            int maxMissilesSeen = 0;
            int maxMeteoritesSeen = 0;
            bool sawFourShips = false;
            string restartedSessionId = initialSessionId;

            for (int step = 0; step < 75; step++)
            {
                _ = await http.PostAsync(new Uri("/api/control?op=step", UriKind.Relative), content: null);
                string stepStateJson = await http.GetStringAsync(new Uri("/api/state", UriKind.Relative));
                using JsonDocument sDoc = JsonDocument.Parse(stepStateJson);
                Assert.False(sDoc.RootElement.GetProperty("humanMode").GetBoolean());
                Assert.True(sDoc.RootElement.GetProperty("rulesEnabled").GetBoolean());
                Assert.Equal(5, sDoc.RootElement.GetProperty("activePlugins").GetArrayLength());
                Assert.Equal(2, sDoc.RootElement.GetProperty("refuelers").GetArrayLength());
                Assert.True(sDoc.RootElement.GetProperty("ruleLogs").GetArrayLength() > 0);
                restartedSessionId = sDoc.RootElement.GetProperty("sessionId").GetString()!;
                sawFourShips |= sDoc.RootElement.GetProperty("ships").GetArrayLength() == 4;
                maxMissilesSeen = Math.Max(maxMissilesSeen, sDoc.RootElement.GetProperty("missiles").GetArrayLength());
                maxMeteoritesSeen = Math.Max(maxMeteoritesSeen, sDoc.RootElement.GetProperty("meteorites").GetArrayLength());
                AssertUniqueFullEntityIds(sDoc.RootElement);

                if (!string.Equals(sDoc.RootElement.GetProperty("status").GetString(), "Running", StringComparison.Ordinal))
                {
                    break;
                }

                if (maxMissilesSeen >= 2 && maxMeteoritesSeen >= 2)
                {
                    break;
                }
            }

            Assert.NotEqual(initialSessionId, restartedSessionId);
            Assert.True(sawFourShips);
            Assert.True(maxMissilesSeen >= 2);
            Assert.True(maxMeteoritesSeen >= 2);
        }
        finally
        {
            await host.StopAsync();
        }
    }

    [Fact]
    public async Task WebCanvasBattleHost_LiveSseStream_ShouldGuaranteeSmoothBoundedMotionZeroStuckKeysAndTapLatch()
    {
        using SpaceBattleCompositionRoot root = new();
        using WebCanvasBattleHost host = new(root, port: 0);
        await host.StartAsync();

        try
        {
            using HttpClient http = new() { BaseAddress = host.BaseUri };
            using CancellationTokenSource cts = new(TimeSpan.FromSeconds(10));
            using HttpResponseMessage sseResp = await http.GetAsync(
                new Uri("/api/stream", UriKind.Relative),
                HttpCompletionOption.ResponseHeadersRead,
                cts.Token);
            Assert.Equal(HttpStatusCode.OK, sseResp.StatusCode);

            await using Stream stream = await sseResp.Content.ReadAsStreamAsync(cts.Token);
            using StreamReader reader = new(stream);

            // Trigger real-time flight with simultaneous thrust + left turn + fire
            _ = await http.PostAsync(new Uri("/api/input?thrust=1&left=1&right=0&fire=1&client=qa&seq=1", UriKind.Relative), null, cts.Token);

            Dictionary<string, (double X, double Y, double Angle)> prevShips = new(StringComparer.Ordinal);
            Dictionary<string, (double X, double Y)> prevMeteorites = new(StringComparer.Ordinal);
            Dictionary<string, (double X, double Y)> prevMissiles = new(StringComparer.Ordinal);
            int lastTick = -1;
            int releasedAtTick = -1;
            int stationaryTicksAfterRelease = 0;
            bool tapSent = false;
            bool tapMoved = false;
            (double X, double Y)? posBeforeTap = null;
            int ticksObserved = 0;

            while (ticksObserved < 25)
            {
                string? line = await reader.ReadLineAsync(cts.Token);
                if (line is null)
                {
                    break;
                }

                if (!line.StartsWith("data: ", StringComparison.Ordinal))
                {
                    continue;
                }

                using JsonDocument doc = JsonDocument.Parse(line["data: ".Length..]);
                JsonElement rootEl = doc.RootElement;
                AssertUniqueFullEntityIds(rootEl);

                int tick = rootEl.GetProperty("tick").GetInt32();
                if (tick <= lastTick)
                {
                    continue;
                }

                int tickDelta = lastTick >= 0 ? tick - lastTick : 1;
                ticksObserved++;

                Dictionary<string, (double X, double Y, double Angle)> currShips = new(StringComparer.Ordinal);
                (double X, double Y, double Angle) playerNow = default;
                (double X, double Y, double Angle)? playerPrev = null;

                foreach (JsonElement sh in rootEl.GetProperty("ships").EnumerateArray())
                {
                    string id = sh.GetProperty("id").GetString()!;
                    double x = sh.GetProperty("x").GetDouble();
                    double y = sh.GetProperty("y").GetDouble();
                    double ang = sh.GetProperty("angleRad").GetDouble();
                    currShips[id] = (x, y, ang);

                    if (prevShips.TryGetValue(id, out (double X, double Y, double Angle) prev))
                    {
                        double stepDist = double.Hypot(x - prev.X, y - prev.Y);
                        Assert.True(
                            stepDist <= (1.65 * tickDelta),
                            $"Ship '{id}' jumped {stepDist:F2} units in {tickDelta} tick(s) at tick {tick}.");
                    }

                    if (sh.GetProperty("fleetIndex").GetInt32() == 0)
                    {
                        playerNow = (x, y, ang);
                        if (prevShips.TryGetValue(id, out (double X, double Y, double Angle) p))
                        {
                            playerPrev = p;
                        }
                    }
                }

                Dictionary<string, (double X, double Y)> currMeteorites = new(StringComparer.Ordinal);
                foreach (JsonElement met in rootEl.GetProperty("meteorites").EnumerateArray())
                {
                    string id = met.GetProperty("id").GetString()!;
                    double x = met.GetProperty("x").GetDouble();
                    double y = met.GetProperty("y").GetDouble();
                    currMeteorites[id] = (x, y);

                    if (prevMeteorites.TryGetValue(id, out (double X, double Y) prev))
                    {
                        double stepDist = double.Hypot(x - prev.X, y - prev.Y);
                        Assert.True(
                            stepDist <= (1.1 * tickDelta),
                            $"Meteorite '{id}' jumped {stepDist:F2} units in {tickDelta} tick(s) at tick {tick}.");
                    }
                }

                Dictionary<string, (double X, double Y)> currMissiles = new(StringComparer.Ordinal);
                foreach (JsonElement ms in rootEl.GetProperty("missiles").EnumerateArray())
                {
                    string id = ms.GetProperty("id").GetString()!;
                    double x = ms.GetProperty("x").GetDouble();
                    double y = ms.GetProperty("y").GetDouble();
                    currMissiles[id] = (x, y);

                    if (prevMissiles.TryGetValue(id, out (double X, double Y) prev))
                    {
                        double stepDist = double.Hypot(x - prev.X, y - prev.Y);
                        Assert.True(
                            stepDist <= (4.25 * tickDelta),
                            $"Missile '{id}' jumped {stepDist:F2} units in {tickDelta} tick(s) at tick {tick}.");
                    }
                }

                if (releasedAtTick < 0 && tick >= 5)
                {
                    _ = await http.PostAsync(new Uri("/api/input?thrust=0&left=0&right=0&fire=0&client=qa&seq=2", UriKind.Relative), null, cts.Token);
                    releasedAtTick = tick;
                }
                else if (releasedAtTick >= 0 && !tapSent && tick >= releasedAtTick + 2 && playerPrev is { } pp)
                {
                    if (double.Hypot(playerNow.X - pp.X, playerNow.Y - pp.Y) < 0.001
                        && Math.Abs(playerNow.Angle - pp.Angle) < 0.001)
                    {
                        stationaryTicksAfterRelease++;
                    }

                    if (stationaryTicksAfterRelease >= 2)
                    {
                        posBeforeTap = (playerNow.X, playerNow.Y);
                        tapSent = true;
                        // Rapid tap (< 10ms) must still latch a move command on the next tick
                        _ = await http.PostAsync(new Uri("/api/input?thrust=1&left=0&right=0&fire=0&client=qa&seq=3", UriKind.Relative), null, cts.Token);
                        _ = await http.PostAsync(new Uri("/api/input?thrust=0&left=0&right=0&fire=0&client=qa&seq=4", UriKind.Relative), null, cts.Token);
                    }
                }
                else if (tapSent && posBeforeTap is { } beforeTap)
                {
                    if (double.Hypot(playerNow.X - beforeTap.X, playerNow.Y - beforeTap.Y) > 0.5)
                    {
                        tapMoved = true;
                    }
                }

                prevShips = currShips;
                prevMeteorites = currMeteorites;
                prevMissiles = currMissiles;
                lastTick = tick;

                if (!string.Equals(rootEl.GetProperty("status").GetString(), "Running", StringComparison.Ordinal))
                {
                    break;
                }
            }

            Assert.True(ticksObserved >= 15);
            Assert.True(stationaryTicksAfterRelease >= 2, "Player ship failed to stop cleanly after releasing keys.");
            Assert.True(tapMoved, "Short thrust tap between ticks was swallowed instead of latching a move.");
        }
        finally
        {
            await host.StopAsync();
        }
    }

    [Fact]
    public async Task WebCanvasBattleHost_DefenseConsoleApis_ShouldSupportWorkerScalingOcpJsonRestoreAndFullTournamentLifecycle()
    {
        using SpaceBattleCompositionRoot root = new();
        using WebCanvasBattleHost host = new(root, port: 0);
        await host.StartAsync();

        try
        {
            using HttpClient http = new() { BaseAddress = host.BaseUri };
            using CancellationTokenSource cts = new(TimeSpan.FromSeconds(20));

            // 1. Verify 4-tab Defense Console HTML shell
            string html = await http.GetStringAsync(new Uri("/", UriKind.Relative), cts.Token);
            Assert.Contains("panel-arena", html, StringComparison.Ordinal);
            Assert.Contains("panel-ocp", html, StringComparison.Ordinal);
            Assert.Contains("panel-tournament", html, StringComparison.Ordinal);
            Assert.Contains("panel-snapshot", html, StringComparison.Ordinal);

            // 2. Dynamic worker scaling + live evacuation of active worker + guard on last worker
            using (JsonDocument addDoc = await PostJsonAsync(http, "/api/workers/scale?op=add", cts.Token))
            {
                Assert.True(addDoc.RootElement.GetProperty("ok").GetBoolean());
                Assert.Equal(3, addDoc.RootElement.GetProperty("workers").GetArrayLength());
            }

            string activeWorkerAfterMigrate;
            using (JsonDocument migDoc = await PostJsonAsync(http, "/api/migrate", cts.Token))
            {
                Assert.True(migDoc.RootElement.GetProperty("ok").GetBoolean());
                string fromWorker = migDoc.RootElement.GetProperty("fromWorker").GetString()!;
                activeWorkerAfterMigrate = migDoc.RootElement.GetProperty("toWorker").GetString()!;
                Assert.NotEqual(fromWorker, activeWorkerAfterMigrate);
            }

            using (JsonDocument evacDoc = await PostJsonAsync(
                http,
                $"/api/workers/scale?op=remove&workerId={Uri.EscapeDataString(activeWorkerAfterMigrate)}",
                cts.Token))
            {
                Assert.True(evacDoc.RootElement.GetProperty("ok").GetBoolean());
                Assert.True(evacDoc.RootElement.GetProperty("evacuated").GetBoolean());
                Assert.NotEqual(activeWorkerAfterMigrate, evacDoc.RootElement.GetProperty("activeWorkerId").GetString());
                Assert.Equal(2, evacDoc.RootElement.GetProperty("workers").GetArrayLength());
            }

            using (JsonDocument shrinkDoc = await PostJsonAsync(http, "/api/workers/scale?op=remove", cts.Token))
            {
                Assert.True(shrinkDoc.RootElement.GetProperty("ok").GetBoolean());
                Assert.Equal(1, shrinkDoc.RootElement.GetProperty("workers").GetArrayLength());
            }

            using (JsonDocument lastGuardDoc = await PostJsonAsync(http, "/api/workers/scale?op=remove", cts.Token))
            {
                Assert.False(lastGuardDoc.RootElement.GetProperty("ok").GetBoolean());
                Assert.Equal(1, lastGuardDoc.RootElement.GetProperty("workers").GetArrayLength());
            }

            using (JsonDocument reAddDoc = await PostJsonAsync(http, "/api/workers/scale?op=add", cts.Token))
            {
                Assert.True(reAddDoc.RootElement.GetProperty("ok").GetBoolean());
                Assert.Equal(2, reAddDoc.RootElement.GetProperty("workers").GetArrayLength());
            }

            // 3. Live Arena JSON snapshot -> graceful shutdown -> deterministic bit-exact restore (even with human input!)
            _ = await PostJsonAsync(http, "/api/control?op=pause", cts.Token);
            _ = await PostJsonAsync(http, "/api/input?thrust=1&left=1&right=0&fire=1&client=e2e&seq=1", cts.Token);
            for (int step = 0; step < 4; step++)
            {
                _ = await PostJsonAsync(http, "/api/control?op=step", cts.Token);
            }

            int restoredTick;
            using (JsonDocument snapDoc = await PostJsonAsync(http, "/api/snapshot/live", cts.Token))
            {
                Assert.True(snapDoc.RootElement.GetProperty("ok").GetBoolean());
                Assert.Equal(2, snapDoc.RootElement.GetProperty("serverInstance").GetInt32());
                int capturedTick = snapDoc.RootElement.GetProperty("capturedTick").GetInt32();
                restoredTick = snapDoc.RootElement.GetProperty("restoredTick").GetInt32();
                Assert.True(capturedTick >= 4);
                Assert.Equal(capturedTick, restoredTick);
                Assert.True(snapDoc.RootElement.GetProperty("bitExactMatch").GetBoolean());
                Assert.True(snapDoc.RootElement.GetProperty("jsonBytes").GetInt32() > 200);
                string prettyJson = snapDoc.RootElement.GetProperty("prettyJson").GetString()!;
                using JsonDocument parsedSnapshot = JsonDocument.Parse(prettyJson);
                Assert.Equal(JsonValueKind.Object, parsedSnapshot.RootElement.ValueKind);
                // Live human commands went through BattleEndpointGateway and are self-contained inside ExecutedCommands!
                Assert.True(
                    parsedSnapshot.RootElement.GetProperty("Games")[0].GetProperty("ExecutedCommands").GetArrayLength() >= 4,
                    "Human commands must be recorded in ServerExecutionSnapshot.ExecutedCommands for cross-process restore.");
            }

            // Confirm restored server continues stepping smoothly and exposes live EndpointMetrics
            _ = await PostJsonAsync(http, "/api/control?op=step", cts.Token);
            using (JsonDocument afterStepDoc = await GetJsonAsync(http, "/api/state", cts.Token))
            {
                Assert.Equal(2, afterStepDoc.RootElement.GetProperty("serverInstance").GetInt32());
                Assert.Equal(restoredTick + 1, afterStepDoc.RootElement.GetProperty("tick").GetInt32());
                Assert.True(afterStepDoc.RootElement.GetProperty("endpointMetrics").GetProperty("accepted").GetInt32() > 0);
            }

            // Reference Scenario 4 deterministic restore demo
            using (JsonDocument demoDoc = await PostJsonAsync(http, "/api/snapshot/demo", cts.Token))
            {
                Assert.True(demoDoc.RootElement.GetProperty("ok").GetBoolean());
                Assert.True(demoDoc.RootElement.GetProperty("bitExactMatch").GetBoolean());
                Assert.Equal(
                    demoDoc.RootElement.GetProperty("referenceTick").GetInt32(),
                    demoDoc.RootElement.GetProperty("restoredTick").GetInt32());
            }

            // 4. OCP comparison on identical seed (Pure BattleCore vs Full RuleBus)
            using (JsonDocument ocpDoc = await PostJsonAsync(http, "/api/ocp/compare?seed=777&maxTicks=40", cts.Token))
            {
                Assert.True(ocpDoc.RootElement.GetProperty("ok").GetBoolean());
                Assert.Equal(777, ocpDoc.RootElement.GetProperty("seed").GetInt32());
                Assert.Equal(0, ocpDoc.RootElement.GetProperty("pureCore").GetProperty("ruleLogEntries").GetInt32());
                JsonElement withPlugins = ocpDoc.RootElement.GetProperty("withPlugins");
                Assert.True(withPlugins.GetProperty("ruleLogEntries").GetInt32() > 0);
                Assert.True(withPlugins.GetProperty("activePlugins").GetArrayLength() >= 4);
            }

            // 5. Context 5 Tournament lifecycle: mini-tournament -> idempotency -> Flow 5.3 -> Flow 5.4 -> reset
            string targetPlayerId;
            using (JsonDocument miniDoc = await PostJsonAsync(http, "/api/tournament/mini", cts.Token))
            {
                Assert.True(miniDoc.RootElement.GetProperty("ok").GetBoolean());
                Assert.Equal(6, miniDoc.RootElement.GetProperty("matchesExecuted").GetInt32());
                Assert.Equal(1, miniDoc.RootElement.GetProperty("duplicatesSkippedInRun").GetInt32());
                JsonElement state = miniDoc.RootElement.GetProperty("state");
                Assert.Equal("Open", state.GetProperty("status").GetString());
                JsonElement board = state.GetProperty("leaderboard");
                Assert.Equal(4, board.GetArrayLength());
                targetPlayerId = board[board.GetArrayLength() - 1].GetProperty("playerId").GetString()!;
            }

            using (JsonDocument dupDoc = await PostJsonAsync(http, "/api/tournament/duplicate", cts.Token))
            {
                Assert.True(dupDoc.RootElement.GetProperty("ok").GetBoolean());
                Assert.Equal("SkippedDuplicateSession", dupDoc.RootElement.GetProperty("outcome").GetString());
                Assert.True(dupDoc.RootElement.GetProperty("state").GetProperty("duplicatesSkipped").GetInt32() >= 2);
            }

            using (JsonDocument deactDoc = await PostJsonAsync(
                http,
                $"/api/tournament/deactivate?playerId={Uri.EscapeDataString(targetPlayerId)}",
                cts.Token))
            {
                Assert.True(deactDoc.RootElement.GetProperty("ok").GetBoolean());
                Assert.Equal("Deactivated", deactDoc.RootElement.GetProperty("status").GetString());
                bool foundFrozen = false;
                foreach (JsonElement row in deactDoc.RootElement.GetProperty("state").GetProperty("leaderboard").EnumerateArray())
                {
                    if (string.Equals(row.GetProperty("playerId").GetString(), targetPlayerId, StringComparison.Ordinal))
                    {
                        foundFrozen = row.GetProperty("isDeactivated").GetBoolean();
                    }
                }

                Assert.True(foundFrozen, "Deactivated player must appear frozen in Top-100 leaderboard.");
            }

            using (JsonDocument closeDoc = await PostJsonAsync(http, "/api/tournament/close-season", cts.Token))
            {
                Assert.True(closeDoc.RootElement.GetProperty("ok").GetBoolean());
                JsonElement state = closeDoc.RootElement.GetProperty("state");
                Assert.Equal("Closed", state.GetProperty("status").GetString());
                Assert.True(state.GetProperty("analyticsExports").GetInt32() >= 1);
                Assert.Equal(4, state.GetProperty("finalStandings").GetProperty("entries").GetArrayLength());
                Assert.Contains(
                    root.LeaderboardEventSink.PublishedEvents.OfType<SeasonClosedEvent>(),
                    e => e.SeasonId == root.SeasonId);
            }

            using (JsonDocument resetDoc = await PostJsonAsync(http, "/api/tournament/reset", cts.Token))
            {
                Assert.True(resetDoc.RootElement.GetProperty("ok").GetBoolean());
                JsonElement state = resetDoc.RootElement.GetProperty("state");
                Assert.Equal("Open", state.GetProperty("status").GetString());
                Assert.Equal(0, state.GetProperty("leaderboard").GetArrayLength());
            }

            // 6. Verify unified Flow 5.3: active arena player ("ТЫ") cannot be deactivated immediately during a running battle!
            PlayerId humanId = root.CreateNamedPlayerId("ТЫ");
            PlayerId enemyId = root.CreateNamedPlayerId("Ас-ИИ");
            await root.EventBus.PublishAsync(
                Contracts.Events.BattleSessionCompletedEvent.CreateVictory(
                    SessionId.New(),
                    root.SeasonId,
                    humanId,
                    enemyId,
                    humanId,
                    isRated: true,
                    totalTicks: 20,
                    root.TimeProvider.GetUtcNow()),
                cts.Token);

            // Wrong SeasonId event must be skipped cleanly without corrupting current season!
            int reportsBeforeWrongSeason = root.TournamentConsumer.Reports.Count;
            await root.EventBus.PublishAsync(
                Contracts.Events.BattleSessionCompletedEvent.CreateVictory(
                    SessionId.New(),
                    SeasonId.Create("stale-season-1999"),
                    humanId,
                    enemyId,
                    enemyId,
                    isRated: true,
                    totalTicks: 20,
                    root.TimeProvider.GetUtcNow()),
                cts.Token);
            Assert.Equal(reportsBeforeWrongSeason, root.TournamentConsumer.Reports.Count);
            Assert.True(root.TournamentConsumer.SkippedWrongSeasonCount >= 1);

            // Request deactivation of "ТЫ" while live Arena battle is Running -> MUST defer as DeactivationRequested!
            using (JsonDocument activeDeactDoc = await PostJsonAsync(
                http,
                $"/api/tournament/deactivate?playerId={Uri.EscapeDataString(humanId.Value.ToString("D"))}",
                cts.Token))
            {
                Assert.True(activeDeactDoc.RootElement.GetProperty("ok").GetBoolean());
                Assert.Equal("DeactivationRequested", activeDeactDoc.RootElement.GetProperty("status").GetString());
            }
        }
        finally
        {
            await host.StopAsync();
        }
    }

    [Fact]
    public async Task WebCanvasBattleHost_Package2GameplayApis_ShouldSupportWeaponsClassesFogOfWarModularPluginsHs10AndHistory()
    {
        using SpaceBattleCompositionRoot root = new();
        using WebCanvasBattleHost host = new(root, port: 0);
        await host.StartAsync();

        try
        {
            using HttpClient http = new() { BaseAddress = host.BaseUri };
            using CancellationTokenSource cts = new(TimeSpan.FromSeconds(20));

            // 1. Live weapon switching (/api/weapon)
            using (JsonDocument laserDoc = await PostJsonAsync(http, "/api/weapon?id=rt-laser", cts.Token))
            {
                Assert.True(laserDoc.RootElement.GetProperty("ok").GetBoolean());
                Assert.Equal("rt-laser", laserDoc.RootElement.GetProperty("weaponId").GetString());
                Assert.Equal(2, laserDoc.RootElement.GetProperty("cooldown").GetInt32());
            }

            using (JsonDocument badWpnDoc = await PostJsonAsync(http, "/api/weapon?id=unknown-gun", cts.Token))
            {
                Assert.False(badWpnDoc.RootElement.GetProperty("ok").GetBoolean());
            }

            // 2. Tactical restart: Interceptor + Hunter AI + 2v2 + Fog of War (3.12) + Piercing (3.9) + Rotate=Fuel (4.2) + modular plugins (4.7)
            using (JsonDocument restartDoc = await PostJsonAsync(
                http,
                "/api/restart?mode=human&shipClass=interceptor&ai=hunter&format=2v2&fog=on&damage=piercing&rotateFuel=on&fuel=on&ammo=on&meteorites=off&refueler=on",
                cts.Token))
            {
                Assert.True(restartDoc.RootElement.GetProperty("restarted").GetBoolean());
                Assert.Equal("interceptor", restartDoc.RootElement.GetProperty("shipClass").GetString());
                Assert.Equal("hunter", restartDoc.RootElement.GetProperty("ai").GetString());
                Assert.True(restartDoc.RootElement.GetProperty("twoVsTwo").GetBoolean());
                Assert.True(restartDoc.RootElement.GetProperty("fogOfWar").GetBoolean());
                Assert.True(restartDoc.RootElement.GetProperty("armorPiercing").GetBoolean());
                Assert.True(restartDoc.RootElement.GetProperty("rotateCostsFuel").GetBoolean());
                Assert.False(restartDoc.RootElement.GetProperty("plugins").GetProperty("meteorites").GetBoolean());
            }

            // Verify server-side Fog of War filters out distant enemy ships (> 48u away) and exposes friendly 2v2 ships
            using (JsonDocument fogStateDoc = await GetJsonAsync(http, "/api/state", cts.Token))
            {
                JsonElement rootEl = fogStateDoc.RootElement;
                Assert.True(rootEl.GetProperty("fogOfWar").GetBoolean());
                Assert.Equal(SpaceBattleCompositionRoot.RealTimeFogVisionRadius, rootEl.GetProperty("visionRadius").GetDouble(), 3);
                Assert.Equal("rt-laser", rootEl.GetProperty("activeWeapon").GetString());
                JsonElement ships = rootEl.GetProperty("ships");
                Assert.Equal(2, ships.GetArrayLength());
                Assert.Equal("rt-interceptor", ships[0].GetProperty("shipClass").GetString());
                Assert.All(ships.EnumerateArray(), static s => Assert.Equal(0, s.GetProperty("fleetIndex").GetInt32()));
                // Modular Flow 4.7: meteorite plugin was disabled!
                Assert.DoesNotContain(
                    rootEl.GetProperty("activePlugins").EnumerateArray().Select(static p => p.GetString() ?? string.Empty),
                    static p => p.Contains("meteorite", StringComparison.OrdinalIgnoreCase));
            }

            // Step 3 ticks in 2v2 human+wingman mode (verifies wingman commands route through BattleEndpointGateway!)
            _ = await PostJsonAsync(http, "/api/control?op=pause", cts.Token);
            _ = await PostJsonAsync(http, "/api/input?thrust=1&left=0&right=0&fire=1&client=p2&seq=1", cts.Token);
            for (int i = 0; i < 3; i++)
            {
                _ = await PostJsonAsync(http, "/api/control?op=step", cts.Token);
            }

            using (JsonDocument afterStepDoc = await GetJsonAsync(http, "/api/state", cts.Token))
            {
                Assert.Equal(3, afterStepDoc.RootElement.GetProperty("tick").GetInt32());
                Assert.True(afterStepDoc.RootElement.GetProperty("endpointMetrics").GetProperty("accepted").GetInt32() >= 3);
                // Verify launched missile carries weaponType metadata
                JsonElement missiles = afterStepDoc.RootElement.GetProperty("missiles");
                if (missiles.GetArrayLength() > 0)
                {
                    Assert.False(string.IsNullOrEmpty(missiles[0].GetProperty("weaponType").GetString()));
                }
            }

            // 3. Context 5 HS-10 Anti-Win-Trading demo + PlayerRatedMatchHistory endpoint
            using (JsonDocument hs10Doc = await PostJsonAsync(http, "/api/tournament/anti-win-trading", cts.Token))
            {
                Assert.True(hs10Doc.RootElement.GetProperty("ok").GetBoolean());
                JsonElement matches = hs10Doc.RootElement.GetProperty("matches");
                Assert.Equal(7, matches.GetArrayLength());
                Assert.True(matches[1].GetProperty("shortMatchPenalty").GetBoolean());
                Assert.Equal(0.0, matches[1].GetProperty("gainMultiplier").GetDouble(), 6);
                Assert.True(matches[3].GetProperty("pairFrequencyPenalty").GetBoolean());
                Assert.Equal(0.5, matches[3].GetProperty("gainMultiplier").GetDouble(), 6);
                Assert.Equal(0.0, matches[6].GetProperty("gainMultiplier").GetDouble(), 6);
            }

            PlayerId aceId = root.CreateNamedPlayerId("ace-vega");
            using (JsonDocument histDoc = await GetJsonAsync(
                http,
                $"/api/tournament/history?playerId={Uri.EscapeDataString(aceId.Value.ToString("D"))}",
                cts.Token))
            {
                Assert.True(histDoc.RootElement.GetProperty("ok").GetBoolean());
                Assert.Equal("ace-vega", histDoc.RootElement.GetProperty("callsign").GetString());
                Assert.Equal(7, histDoc.RootElement.GetProperty("totalMatches").GetInt32());
                Assert.Equal(7, histDoc.RootElement.GetProperty("wins").GetInt32());
                Assert.Equal(7, histDoc.RootElement.GetProperty("entries").GetArrayLength());
            }
        }
        finally
        {
            await host.StopAsync();
        }
    }

    [Fact]
    public async Task WebCanvasBattleHost_Package3CoursePractices_ShouldSupportWebSocketTwoProcessMigrationBenchmarkAndHotReload()
    {
        using SpaceBattleCompositionRoot root = new();
        using WebCanvasBattleHost host = new(root, port: 0);
        await host.StartAsync();

        try
        {
            using HttpClient http = new() { BaseAddress = host.BaseUri };
            using CancellationTokenSource cts = new(TimeSpan.FromSeconds(30));

            // 1. Bidirectional WebSocket (/ws) upgrade, ping/pong, weapon switch, input, command with generation
            using (ClientWebSocket ws = new())
            {
                Uri wsUri = new($"ws://127.0.0.1:{host.Port}/ws");
                await ws.ConnectAsync(wsUri, cts.Token);

                string initialFrame = await ReceiveWebSocketTextAsync(ws, cts.Token);
                using (JsonDocument initDoc = JsonDocument.Parse(initialFrame))
                {
                    Assert.True(initDoc.RootElement.TryGetProperty("sessionId", out _));
                }

                await SendWebSocketTextAsync(ws, "{\"type\":\"ping\"}", cts.Token);
                JsonElement pong = await ReceiveWebSocketByTypeAsync(ws, "pong", cts.Token);
                Assert.True(pong.GetProperty("wsClients").GetInt32() >= 1);

                await SendWebSocketTextAsync(ws, "{\"type\":\"weapon\",\"id\":\"rt-torpedo\"}", cts.Token);
                JsonElement weaponAck = await ReceiveWebSocketByTypeAsync(ws, "weaponAck", cts.Token);
                Assert.True(weaponAck.GetProperty("ok").GetBoolean());
                Assert.Equal("rt-torpedo", weaponAck.GetProperty("weaponId").GetString());

                await SendWebSocketTextAsync(ws, "{\"type\":\"command\",\"action\":\"move\",\"generation\":0}", cts.Token);
                JsonElement cmdAck = await ReceiveWebSocketByTypeAsync(ws, "commandAck", cts.Token);
                Assert.True(cmdAck.GetProperty("routed").GetBoolean());

                await SendWebSocketTextAsync(ws, "{malformed", cts.Token);
                await SendWebSocketTextAsync(ws, "{\"type\":\"input\",\"thrust\":true,\"left\":false,\"right\":false,\"fire\":false,\"seq\":1}", cts.Token);
                JsonElement inputAck = await ReceiveWebSocketByTypeAsync(ws, "ack", cts.Token);
                Assert.True(inputAck.GetProperty("accepted").GetBoolean());

                await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "test-done", cts.Token);
            }

            // 2. Synthetic Endpoint Load Benchmark (1W vs 2W + Stale Gen<N rejection)
            using (JsonDocument benchDoc = await PostJsonAsync(http, "/api/benchmark?messages=400&sessions=4&workers=2", cts.Token))
            {
                Assert.True(benchDoc.RootElement.GetProperty("ok").GetBoolean());
                Assert.True(benchDoc.RootElement.GetProperty("singleWorker").GetProperty("messagesPerSecond").GetDouble() > 0.0);
                Assert.True(benchDoc.RootElement.GetProperty("multiWorker").GetProperty("messagesPerSecond").GetDouble() > 0.0);
                Assert.Equal(2, benchDoc.RootElement.GetProperty("staleGenerationMessagesRejected").GetInt32());
            }

            // 3. Live PRAC01-06 patterns (4-Level IoC HotSwap, ScopedBattleCommand, Bridge O(1) Stop, 2PC Rollback, DynamicAdapter, MacroBuilder)
            using (JsonDocument patDoc = await PostJsonAsync(http, "/api/ioc/patterns?moveCost=3", cts.Token))
            {
                JsonElement el = patDoc.RootElement;
                Assert.True(el.GetProperty("ok").GetBoolean());
                Assert.Equal(1, el.GetProperty("hotReloadVersionBefore").GetInt32());
                Assert.Equal(2, el.GetProperty("hotReloadVersionAfter").GetInt32());
                Assert.Equal(3, el.GetProperty("fuelMoveCostAfterReload").GetInt32());
                Assert.True(el.GetProperty("scopedCommandRestoredPreviousScope").GetBoolean());
                Assert.True(el.GetProperty("bridgeStopCancelledInO1").GetBoolean());
                Assert.True(el.GetProperty("twoPhaseCommitRolledBackOnFailure").GetBoolean());
                Assert.Equal(50, el.GetProperty("transactionStoreValueAfterRollback").GetInt32());
                Assert.Equal("Probe:E=99", el.GetProperty("dynamicAdapterResult").GetString());
                Assert.Equal(2, el.GetProperty("macroBuilderReplicas").GetInt32());
                Assert.Equal(2, el.GetProperty("ioCMacroCommandSteps").GetInt32());
            }

            // 4. Real Two-OS-Process Live Game Migration (Process A -> JSON -> Process B with PID A != PID B & Bit-Exact Match!)
            using (JsonDocument twoProcDoc = await PostJsonAsync(http, "/api/snapshot/two-process?seed=4242&splitTick=8", cts.Token))
            {
                JsonElement el = twoProcDoc.RootElement;
                Assert.True(el.GetProperty("ok").GetBoolean());
                Assert.True(el.GetProperty("differentOsProcesses").GetBoolean());
                Assert.NotEqual(
                    el.GetProperty("sourceProcessId").GetInt32(),
                    el.GetProperty("targetProcessId").GetInt32());
                Assert.True(el.GetProperty("splitRadarMatched").GetBoolean());
                Assert.True(el.GetProperty("finalBitExactMatch").GetBoolean());
                Assert.Equal(8, el.GetProperty("splitTick").GetInt32());
                Assert.True(el.GetProperty("snapshotJsonBytes").GetInt32() > 500);
            }
        }
        finally
        {
            await host.StopAsync();
        }
    }

    private static async Task SendWebSocketTextAsync(ClientWebSocket ws, string text, CancellationToken cancellationToken)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        await ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, endOfMessage: true, cancellationToken);
    }

    private static async Task<string> ReceiveWebSocketTextAsync(ClientWebSocket ws, CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[16384];
        using MemoryStream ms = new();
        while (true)
        {
            WebSocketReceiveResult result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), cancellationToken);
            if (result.Count > 0)
            {
                ms.Write(buffer, 0, result.Count);
            }

            if (result.EndOfMessage)
            {
                return Encoding.UTF8.GetString(ms.ToArray());
            }
        }
    }

    private static async Task<JsonElement> ReceiveWebSocketByTypeAsync(
        ClientWebSocket ws,
        string expectedType,
        CancellationToken cancellationToken)
    {
        for (int attempt = 0; attempt < 25; attempt++)
        {
            string raw = await ReceiveWebSocketTextAsync(ws, cancellationToken);
            using JsonDocument doc = JsonDocument.Parse(raw);
            if (doc.RootElement.TryGetProperty("type", out JsonElement typeProp)
                && string.Equals(typeProp.GetString(), expectedType, StringComparison.Ordinal))
            {
                return doc.RootElement.Clone();
            }
        }

        throw new TimeoutException($"Did not receive WebSocket message of type '{expectedType}'.");
    }

    private static async Task<JsonDocument> PostJsonAsync(HttpClient http, string relativeUri, CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await http.PostAsync(new Uri(relativeUri, UriKind.Relative), content: null, cancellationToken);
        _ = response.EnsureSuccessStatusCode();
        string body = await response.Content.ReadAsStringAsync(cancellationToken);
        return JsonDocument.Parse(body);
    }

    private static async Task<JsonDocument> GetJsonAsync(HttpClient http, string relativeUri, CancellationToken cancellationToken)
    {
        string body = await http.GetStringAsync(new Uri(relativeUri, UriKind.Relative), cancellationToken);
        return JsonDocument.Parse(body);
    }

    private static void AssertUniqueFullEntityIds(JsonElement root)
    {
        string[] collections = ["ships", "missiles", "meteorites", "refuelers"];
        for (int i = 0; i < collections.Length; i++)
        {
            JsonElement array = root.GetProperty(collections[i]);
            HashSet<string> ids = new(StringComparer.Ordinal);
            foreach (JsonElement item in array.EnumerateArray())
            {
                string id = item.GetProperty("id").GetString()!;
                Assert.Equal(32, id.Length);
                Assert.True(ids.Add(id), $"Duplicate entity ID '{id}' in '{collections[i]}'.");
            }
        }
    }

    private sealed class ManualTimeProvider : TimeProvider
    {
        private DateTimeOffset _utcNow;

        public ManualTimeProvider(DateTimeOffset initialUtc)
        {
            _utcNow = initialUtc.ToUniversalTime();
        }

        public override DateTimeOffset GetUtcNow()
        {
            return _utcNow;
        }

        public void Advance(TimeSpan delta)
        {
            _utcNow = _utcNow.Add(delta);
        }
    }
}
