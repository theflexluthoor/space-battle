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

    public static IReadOnlyList<Assembly> AllDomainAndContractAssemblies { get; } =
    [
        Contracts,
        BattleCore,
        Rules,
        Tournament,
    ];
}
