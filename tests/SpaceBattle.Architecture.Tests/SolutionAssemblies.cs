using System.Reflection;

namespace SpaceBattle.Architecture.Tests;

internal static class SolutionAssemblies
{
    public const string ContractsName = "SpaceBattle.Contracts";
    public const string BattleCoreName = "SpaceBattle.BattleCore";
    public const string RulesName = "SpaceBattle.Rules";
    public const string TournamentName = "SpaceBattle.Tournament";
    public const string AppName = "SpaceBattle.App";

    public static Assembly Contracts { get; } = Assembly.Load(ContractsName);

    public static Assembly BattleCore { get; } = Assembly.Load(BattleCoreName);

    public static Assembly Rules { get; } = Assembly.Load(RulesName);

    public static Assembly Tournament { get; } = Assembly.Load(TournamentName);

    public static Assembly App { get; } = Assembly.Load(AppName);

    public static IReadOnlyList<string> AllSolutionAssemblyNames { get; } =
    [
        ContractsName,
        BattleCoreName,
        RulesName,
        TournamentName,
        AppName,
    ];

    public static IReadOnlyList<Assembly> AllDomainAndContractAssemblies { get; } =
    [
        Contracts,
        BattleCore,
        Rules,
        Tournament,
    ];

    public static IReadOnlyList<Assembly> AllSolutionAssemblies { get; } =
    [
        Contracts,
        BattleCore,
        Rules,
        Tournament,
        App,
    ];

    public static string FindRepositoryRoot()
    {
        DirectoryInfo? current = new(AppContext.BaseDirectory);

        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "SpaceBattle.slnx")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate repository root containing SpaceBattle.slnx.");
    }
}
