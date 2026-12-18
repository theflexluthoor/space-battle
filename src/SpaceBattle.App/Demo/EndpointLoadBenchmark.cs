using System.Diagnostics;
using System.Globalization;

using SpaceBattle.App.Bots;
using SpaceBattle.App.Composition;
using SpaceBattle.App.Endpoint;
using SpaceBattle.BattleCore.Abstractions;
using SpaceBattle.BattleCore.Commands;
using SpaceBattle.BattleCore.Execution;
using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.App.Demo;

/// <summary>
/// Single-run synthetic throughput measurement across <see cref="BattleEndpointGateway"/> and <see cref="BattleExecutionServer"/>.
/// </summary>
public sealed record EndpointBenchmarkRun(
    int WorkerCount,
    int SessionCount,
    int SubmittedMessages,
    int AcceptedMessages,
    int TicksExecuted,
    double ElapsedMs,
    double MessagesPerSecond,
    double TicksPerSecond);

/// <summary>
/// Comparative synthetic load benchmark report (1 worker vs N workers) plus step-generation guard verification (PRAC03, LEC05).
/// </summary>
public sealed record EndpointBenchmarkReport(
    EndpointBenchmarkRun SingleWorker,
    EndpointBenchmarkRun MultiWorker,
    double ThroughputRatio,
    int StaleGenerationMessagesRejected,
    string Summary);

/// <summary>
/// Synthetic throughput benchmark evaluating Endpoint O(1) routing, Rate Limiter, and multi-worker BattleExecutionServer scaling (PRAC03, LEC05).
/// </summary>
public static class EndpointLoadBenchmark
{
    public static async Task<EndpointBenchmarkReport> RunAsync(
        int messageCount = 1200,
        int sessionCount = 8,
        int multiWorkerCount = 3,
        CancellationToken cancellationToken = default)
    {
        int clampedMessages = Math.Clamp(messageCount, 100, 10000);
        int clampedSessions = Math.Clamp(sessionCount, 2, 16);
        int clampedWorkers = Math.Clamp(multiWorkerCount, 2, 8);

        EndpointBenchmarkRun singleRun = await RunSingleConfigurationAsync(
            workerCount: 1,
            clampedSessions,
            clampedMessages,
            cancellationToken).ConfigureAwait(false);

        EndpointBenchmarkRun multiRun = await RunSingleConfigurationAsync(
            workerCount: clampedWorkers,
            clampedSessions,
            clampedMessages,
            cancellationToken).ConfigureAwait(false);

        int staleRejected = VerifyStepGenerationGuard();

        double ratio = singleRun.MessagesPerSecond > 0.0
            ? Math.Round(multiRun.MessagesPerSecond / singleRun.MessagesPerSecond, 2)
            : 1.0;

        string summary = string.Create(
            CultureInfo.InvariantCulture,
            $"Endpoint Benchmark ({clampedMessages} msgs / {clampedSessions} sessions): 1W = {singleRun.MessagesPerSecond:F0} req/s ({singleRun.ElapsedMs:F1} ms) vs {clampedWorkers}W = {multiRun.MessagesPerSecond:F0} req/s ({multiRun.ElapsedMs:F1} ms) | Ratio: {ratio:F2}x | Stale Gen<N rejected: {staleRejected}");

        return new EndpointBenchmarkReport(
            singleRun,
            multiRun,
            ratio,
            staleRejected,
            summary);
    }

    private static async Task<EndpointBenchmarkRun> RunSingleConfigurationAsync(
        int workerCount,
        int sessionCount,
        int messageCount,
        CancellationToken cancellationToken)
    {
        using SpaceBattleCompositionRoot root = new(endpointRateLimitPerSecond: Math.Max(20000, messageCount * 4));
        WorkerOptions options = WorkerOptions.Create(
            inputQueueCapacity: 2048,
            maxInputBatchSize: 64,
            maxMessagesPerGameQuantum: 32,
            maxForwardingHops: 8,
            idleWaitTimeout: TimeSpan.FromMilliseconds(1),
            orphanIdleTimeout: TimeSpan.FromMinutes(5)).Value;

        using BattleExecutionServer server = new(root.TimeProvider, options, initialWorkerCount: workerCount);
        BattleEndpointGateway gateway = root.CreateEndpointGateway(server);

        List<AssembledBattleSetup> setups = new(sessionCount);
        List<RoutedSessionHandle> handles = new(sessionCount);

        try
        {
            for (int i = 0; i < sessionCount; i++)
            {
                AssembledBattleSetup setup = root.CreateSingleShipDuelSetup(
                    SessionId.New(),
                    seed: 500 + i,
                    maxTicks: 40,
                    withRulePlugins: true,
                    firstBotFactory: static () => new IdleBotCommandSource(),
                    secondBotFactory: static () => new IdleBotCommandSource());
                RoutedSessionHandle handle = await root
                    .RegisterRoutedGameAsync(server, setup, cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
                setups.Add(setup);
                handles.Add(handle);
            }

            Stopwatch sw = Stopwatch.StartNew();
            int accepted = 0;
            for (int i = 0; i < messageCount; i++)
            {
                int slot = i % sessionCount;
                AssembledBattleSetup target = setups[slot];
                IBattleCommand cmd = (i % 2 == 0)
                    ? RotateShipCommand.Create(target.FirstFlagshipId, RotationDirection.CounterClockwise, 1).Value
                    : MoveShipCommand.Create(target.FirstFlagshipId).Value;

                DomainResult submit = gateway.SubmitUserMessage(
                    string.Create(CultureInfo.InvariantCulture, $"bench-client-{slot}"),
                    target.Session.Id,
                    new SubmitFleetCommandMessage(target.FirstFleetId, cmd, expectedTickGeneration: 0));
                if (submit.IsSuccess)
                {
                    accepted++;
                }
            }

            // Execute 8 parallel ticks per session across the worker pool to measure worker parallelism.
            const int ticksPerSession = 8;
            Task[] tickTasks = new Task[sessionCount];
            for (int i = 0; i < sessionCount; i++)
            {
                BattleSessionExecutionProxy proxy = handles[i].Proxy;
                tickTasks[i] = Task.Run(async () =>
                {
                    for (int t = 0; t < ticksPerSession; t++)
                    {
                        _ = await proxy.StepTickAsync(cancellationToken).ConfigureAwait(false);
                    }
                }, cancellationToken);
            }

            await Task.WhenAll(tickTasks).ConfigureAwait(false);
            sw.Stop();

            double elapsedMs = Math.Max(0.1, sw.Elapsed.TotalMilliseconds);
            double elapsedSec = elapsedMs / 1000.0;
            int totalTicks = sessionCount * ticksPerSession;

            return new EndpointBenchmarkRun(
                workerCount,
                sessionCount,
                messageCount,
                accepted,
                totalTicks,
                Math.Round(elapsedMs, 2),
                Math.Round(accepted / elapsedSec, 1),
                Math.Round(totalTicks / elapsedSec, 1));
        }
        finally
        {
            for (int i = 0; i < handles.Count; i++)
            {
                handles[i].Dispose();
            }
        }
    }

    private static int VerifyStepGenerationGuard()
    {
        using SpaceBattleCompositionRoot root = new();
        AssembledBattleSetup setup = root.CreateSingleShipDuelSetup(
            SessionId.New(),
            seed: 901,
            maxTicks: 10,
            withRulePlugins: false,
            firstBotFactory: static () => new IdleBotCommandSource(),
            secondBotFactory: static () => new IdleBotCommandSource());

        GameActor actor = new(setup.Session, setup.FleetCommandSources, root.TimeProvider.GetUtcNow());
        _ = actor.StepSingleTick(); // Tick 1
        _ = actor.StepSingleTick(); // Tick 2
        _ = actor.StepSingleTick(); // Tick 3

        // Stale messages targeting generation 0 and 2 (< current tick 3) MUST be rejected!
        _ = actor.EnqueueFleetCommand(setup.FirstFleetId, MoveShipCommand.Create(setup.FirstFlagshipId).Value, expectedTickGeneration: 0);
        _ = actor.EnqueueFleetCommand(setup.FirstFleetId, MoveShipCommand.Create(setup.FirstFlagshipId).Value, expectedTickGeneration: 2);
        // Fresh message targeting generation 3 (>= current tick 3) MUST succeed!
        _ = actor.EnqueueFleetCommand(setup.FirstFleetId, MoveShipCommand.Create(setup.FirstFlagshipId).Value, expectedTickGeneration: 3);

        return actor.RejectedStaleGenerationCount;
    }
}
