using System.Globalization;
using System.Text;

using SpaceBattle.App.Composition;
using SpaceBattle.App.Demo;

Console.OutputEncoding = Encoding.UTF8;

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
        await facade.RunInteractiveHumanVsBotConsoleAsync().ConfigureAwait(false);
    },
    ["6"] = async () =>
    {
        using SpaceBattleCompositionRoot root = new();
        TournamentDemoFacade facade = new(root, Console.Out);
        await facade.RunPlayableWebCanvasServerAsync(port: 5080).ConfigureAwait(false);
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
    Console.WriteLine("  0. Exit");
    Console.Write("Select scenario [0-6]: ");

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
        Console.WriteLine("Unknown choice. Enter 0-6 (or run with --auto / --play / --web).");
    }
}
