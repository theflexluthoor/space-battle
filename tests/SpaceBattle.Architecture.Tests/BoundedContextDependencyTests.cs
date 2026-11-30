using System.Reflection;
using NetArchTest.Rules;

namespace SpaceBattle.Architecture.Tests;

public sealed class BoundedContextDependencyTests
{
    [Fact]
    public void Contracts_ShouldNotDependOnAnyDomainContextOrHost()
    {
        string[] forbidden =
        [
            SolutionAssemblies.BattleCoreName,
            SolutionAssemblies.RulesName,
            SolutionAssemblies.TournamentName,
            SolutionAssemblies.AppName,
        ];

        AssertAssemblyHasNoForbiddenDependencies(SolutionAssemblies.Contracts, forbidden);
    }

    [Fact]
    public void BattleCore_ShouldNotDependOnRulesTournamentOrHost()
    {
        string[] forbidden =
        [
            SolutionAssemblies.RulesName,
            SolutionAssemblies.TournamentName,
            SolutionAssemblies.AppName,
        ];

        AssertAssemblyHasNoForbiddenDependencies(SolutionAssemblies.BattleCore, forbidden);
    }

    [Fact]
    public void Tournament_ShouldNotDependOnBattleCoreRulesOrHost()
    {
        string[] forbidden =
        [
            SolutionAssemblies.BattleCoreName,
            SolutionAssemblies.RulesName,
            SolutionAssemblies.AppName,
        ];

        AssertAssemblyHasNoForbiddenDependencies(SolutionAssemblies.Tournament, forbidden);
    }

    [Fact]
    public void Rules_ShouldNotDependOnTournamentOrHost()
    {
        string[] forbidden =
        [
            SolutionAssemblies.TournamentName,
            SolutionAssemblies.AppName,
        ];

        AssertAssemblyHasNoForbiddenDependencies(SolutionAssemblies.Rules, forbidden);
    }

    [Fact]
    public void DomainAndContractAssemblies_ShouldNotDependOnSystemConsole()
    {
        foreach (Assembly assembly in SolutionAssemblies.AllDomainAndContractAssemblies)
        {
            TestResult result = Types.InAssembly(assembly)
                .ShouldNot()
                .HaveDependencyOn("System.Console")
                .GetResult();

            Assert.True(
                result.IsSuccessful,
                $"{assembly.GetName().Name} must not depend on System.Console. Failing types: {FormatFailingTypes(result)}");
        }
    }

    private static void AssertAssemblyHasNoForbiddenDependencies(Assembly sourceAssembly, string[] forbiddenAssemblyNames)
    {
        string sourceName = sourceAssembly.GetName().Name ?? sourceAssembly.FullName ?? "Unknown";

        // 1. Project/assembly reference level check (catches even unused <ProjectReference> links)
        HashSet<string> referencedNames = sourceAssembly
            .GetReferencedAssemblies()
            .Select(static name => name.Name)
            .Where(static name => !string.IsNullOrWhiteSpace(name))
            .Cast<string>()
            .ToHashSet(StringComparer.Ordinal);

        foreach (string forbidden in forbiddenAssemblyNames)
        {
            Assert.False(
                referencedNames.Contains(forbidden),
                $"Assembly '{sourceName}' must not reference '{forbidden}'.");
        }

        // 2. IL type-dependency level check via NetArchTest
        TestResult result = Types.InAssembly(sourceAssembly)
            .ShouldNot()
            .HaveDependencyOnAny(forbiddenAssemblyNames)
            .GetResult();

        Assert.True(
            result.IsSuccessful,
            $"Assembly '{sourceName}' has forbidden type dependencies: {FormatFailingTypes(result)}");
    }

    private static string FormatFailingTypes(TestResult result)
    {
        if (result.FailingTypeNames is null || result.FailingTypeNames.Count == 0)
        {
            return "(none)";
        }

        return string.Join(", ", result.FailingTypeNames);
    }
}
