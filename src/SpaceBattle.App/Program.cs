using System.Globalization;
using System.Text;

using SpaceBattle.App.Composition;
using SpaceBattle.App.Demo;

Console.OutputEncoding = Encoding.UTF8;

if (args.Any(static arg => string.Equals(arg, "--bench", StringComparison.OrdinalIgnoreCase)))
{
    EndpointBenchmarkReport bench = await EndpointLoadBenchmark.RunAsync().ConfigureAwait(false);
    Console.WriteLine(bench.Summary);
    return;
}

int exportFlagIndex = Array.FindIndex(args, static arg => string.Equals(arg, "--export-snapshot", StringComparison.OrdinalIgnoreCase));
if (exportFlagIndex >= 0 && exportFlagIndex + 1 < args.Length)
{
    string exportPath = args[exportFlagIndex + 1];
    int seed = exportFlagIndex + 2 < args.Length && int.TryParse(args[exportFlagIndex + 2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int s) ? s : 4242;
    int splitTick = exportFlagIndex + 3 < args.Length && int.TryParse(args[exportFlagIndex + 3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int st) ? st : 10;
    int maxTicks = exportFlagIndex + 4 < args.Length && int.TryParse(args[exportFlagIndex + 4], NumberStyles.Integer, CultureInfo.InvariantCulture, out int mt) ? mt : 24;

    CrossProcessMigrationEnvelope env = await CrossProcessMigrationRunner
        .ExportSnapshotToFileAsync(exportPath, seed, splitTick, maxTicks)
        .ConfigureAwait(false);
    Console.WriteLine(string.Create(
        CultureInfo.InvariantCulture,
        $"[Process A PID={env.SourceProcessId}] Exported tick {env.SplitTick} snapshot -> {exportPath} (SHA={env.RadarAtSplitSha256[..12]})."));
    return;
}

int importFlagIndex = Array.FindIndex(args, static arg => string.Equals(arg, "--import-snapshot", StringComparison.OrdinalIgnoreCase));
if (importFlagIndex >= 0 && importFlagIndex + 1 < args.Length)
{
    string importPath = args[importFlagIndex + 1];
    CrossProcessMigrationVerification verification = await CrossProcessMigrationRunner
        .ImportSnapshotFromFileAndVerifyAsync(importPath)
        .ConfigureAwait(false);
    Console.WriteLine(string.Create(
        CultureInfo.InvariantCulture,
        $"[Process B PID={verification.TargetProcessId}] Restored from PID={verification.SourceProcessId} at tick {verification.SplitTick} -> final tick {verification.FinalTick} ({verification.FinalOutcome}) | Bit-Exact: {verification.FinalBitExactMatch}."));
    Console.WriteLine(CrossProcessMigrationRunner.SerializeVerificationLine(verification));
    return;
}

if (args.Any(static arg => string.Equals(arg, "--two-process-demo", StringComparison.OrdinalIgnoreCase)))
{
    CrossProcessMigrationVerification demo = await CrossProcessMigrationRunner
        .SpawnTwoProcessMigrationDemoAsync()
        .ConfigureAwait(false);
    Console.WriteLine(string.Create(
        CultureInfo.InvariantCulture,
        $"Two-Process Live Migration: PID {demo.SourceProcessId} -> PID {demo.TargetProcessId} (Different OS Processes: {demo.DifferentOsProcesses}) | Tick {demo.SplitTick} -> {demo.FinalTick} | Bit-Exact: {demo.FinalBitExactMatch} | JSON: {demo.SnapshotJsonBytes} bytes"));
    return;
}

if (args.Any(static arg => string.Equals(arg, "--auto", StringComparison.OrdinalIgnoreCase)
    || string.Equals(arg, "--demo", StringComparison.OrdinalIgnoreCase)))
{
    using SpaceBattleCompositionRoot autoRoot = new();
    TournamentDemoFacade autoFacade = new(autoRoot, Console.Out);

    _ = await autoFacade.RunLiveBotBattleWithMigrationAsync(interactive: false, maxDemoTicks: 24).ConfigureAwait(false);
    Console.WriteLine();
    _ = autoFacade.RunOcpPluginsComparison();
    Console.WriteLine();
    _ = await autoFacade.RunEndToEndMiniTournamentAsync().ConfigureAwait(false);
    Console.WriteLine();
    _ = await autoFacade.RunJsonSnapshotAndRestoreDemoAsync().ConfigureAwait(false);
    return;
}

if (args.Any(static arg => string.Equals(arg, "--play", StringComparison.OrdinalIgnoreCase)
    || string.Equals(arg, "--console", StringComparison.OrdinalIgnoreCase)))
{
    using SpaceBattleCompositionRoot playRoot = new();
    TournamentDemoFacade playFacade = new(playRoot, Console.Out);
    using CancellationTokenSource cts = new();
    Console.CancelKeyPress += (_, e) =>
    {
        e.Cancel = true;
        cts.Cancel();
    };
    await playFacade.RunInteractiveHumanVsBotConsoleAsync(cts.Token).ConfigureAwait(false);
    return;
}

if (args.Any(static arg => string.Equals(arg, "--web", StringComparison.OrdinalIgnoreCase)))
{
    int port = 5080;
    for (int i = 0; i < args.Length - 1; i++)
    {
        if (string.Equals(args[i], "--web", StringComparison.OrdinalIgnoreCase)
            && int.TryParse(args[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed)
            && parsed >= 0)
        {
            port = parsed;
            break;
        }
    }

    using SpaceBattleCompositionRoot webRoot = new();
    TournamentDemoFacade webFacade = new(webRoot, Console.Out);
    using CancellationTokenSource cts = new();
    Console.CancelKeyPress += (_, e) =>
    {
        e.Cancel = true;
        cts.Cancel();
    };
    await webFacade.RunPlayableWebCanvasServerAsync(port, cts.Token).ConfigureAwait(false);
    return;
}

Dictionary<string, Func<Task>> menuActions = new(StringComparer.OrdinalIgnoreCase)
{
    ["1"] = async () =>
    {
        using SpaceBattleCompositionRoot root = new();
        TournamentDemoFacade facade = new(root, Console.Out);
        _ = await facade.RunLiveBotBattleWithMigrationAsync(interactive: true).ConfigureAwait(false);
    },
    ["2"] = () =>
    {
        using SpaceBattleCompositionRoot root = new();
        TournamentDemoFacade facade = new(root, Console.Out);
        _ = facade.RunOcpPluginsComparison();
        return Task.CompletedTask;
    },
    ["3"] = async () =>
    {
        using SpaceBattleCompositionRoot root = new();
        TournamentDemoFacade facade = new(root, Console.Out);
        _ = await facade.RunEndToEndMiniTournamentAsync().ConfigureAwait(false);
    },
    ["4"] = async () =>
    {
        using SpaceBattleCompositionRoot root = new();
        TournamentDemoFacade facade = new(root, Console.Out);
        _ = await facade.RunJsonSnapshotAndRestoreDemoAsync().ConfigureAwait(false);
    },
    ["5"] = async () =>
    {
        using SpaceBattleCompositionRoot root = new();
        TournamentDemoFacade facade = new(root, Console.Out);
        using CancellationTokenSource cts = new();
        ConsoleCancelEventHandler handler = (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };
        Console.CancelKeyPress += handler;
        try
        {
            await facade.RunInteractiveHumanVsBotConsoleAsync(cts.Token).ConfigureAwait(false);
        }
        finally
        {
            Console.CancelKeyPress -= handler;
        }
    },
    ["6"] = async () =>
    {
        using SpaceBattleCompositionRoot root = new();
        TournamentDemoFacade facade = new(root, Console.Out);
        using CancellationTokenSource cts = new();
        ConsoleCancelEventHandler handler = (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };
        Console.CancelKeyPress += handler;
        try
        {
            await facade.RunPlayableWebCanvasServerAsync(port: 5080, cts.Token).ConfigureAwait(false);
        }
        finally
        {
            Console.CancelKeyPress -= handler;
        }
    },
    ["7"] = async () =>
    {
        EndpointBenchmarkReport bench = await EndpointLoadBenchmark.RunAsync().ConfigureAwait(false);
        Console.WriteLine(bench.Summary);
        CrossProcessMigrationVerification twoProc = await CrossProcessMigrationRunner.SpawnTwoProcessMigrationDemoAsync().ConfigureAwait(false);
        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"Two-Process Migration: PID {twoProc.SourceProcessId} -> PID {twoProc.TargetProcessId} | Bit-Exact: {twoProc.FinalBitExactMatch}"));
        using SpaceBattleCompositionRoot root = new();
        CoursePatternsReport patterns = CoursePatternsShowcase.ExecuteLiveVerification(root);
        Console.WriteLine(patterns.Summary);
    },
};

while (true)
{
    Console.WriteLine();
    Console.WriteLine("============================================================");
    Console.WriteLine("  SPACE BATTLE – Modular Monolith Demo (Contexts 3 + 4 + 5) ");
    Console.WriteLine("============================================================");
    Console.WriteLine("  1. Live 2D Console Battle (Bot vs Bot) + Thread Migration");
    Console.WriteLine("  2. OCP Comparison: Pure BattleCore vs Full RuleBus Plugins");
    Console.WriteLine("  3. End-to-End Mini-Tournament (Elo, Top-100, 5.3, 5.4)");
    Console.WriteLine("  4. Live JSON Snapshot -> Shutdown -> Deterministic Restore");
    Console.WriteLine("  5. Interactive Console Duel (Human vs AI)");
    Console.WriteLine("  6. Real-Time 60 FPS HTML5 Canvas Arena (--web)");
    Console.WriteLine("  7. Endpoint Benchmark, 2-Process Migration & PRAC01-06 Showcase");
    Console.WriteLine("  0. Exit");
    Console.Write("Select scenario [0-7]: ");

    string? input = Console.ReadLine()?.Trim();
    if (string.IsNullOrEmpty(input) || string.Equals(input, "0", StringComparison.Ordinal))
    {
        break;
    }

    if (menuActions.TryGetValue(input, out Func<Task>? action))
    {
        Console.WriteLine();
        await action().ConfigureAwait(false);
    }
    else
    {
        Console.WriteLine("Unknown choice. Enter 0-7 (or run with --auto / --play / --web / --bench / --two-process-demo).");
    }
}
