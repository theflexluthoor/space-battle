using System.Reflection;
using System.Xml.Linq;
using NetArchTest.Rules;

namespace SpaceBattle.Architecture.Tests;

public sealed class BoundedContextDependencyTests
{
    [Fact]
    public void Contracts_ShouldNotDependOnAnyDomainContextOrHost()
    {
        AssertAllowedSolutionDependencies(SolutionAssemblies.Contracts, allowedSolutionDependencies: []);
    }

    [Fact]
    public void BattleCore_ShouldOnlyDependOnContracts()
    {
        AssertAllowedSolutionDependencies(
            SolutionAssemblies.BattleCore,
            allowedSolutionDependencies: [SolutionAssemblies.ContractsName]);
    }

    [Fact]
    public void Tournament_ShouldOnlyDependOnContracts()
    {
        AssertAllowedSolutionDependencies(
            SolutionAssemblies.Tournament,
            allowedSolutionDependencies: [SolutionAssemblies.ContractsName]);
    }

    [Fact]
    public void Rules_ShouldOnlyDependOnContractsAndBattleCoreExtensionBoundary()
    {
        AssertAllowedSolutionDependencies(
            SolutionAssemblies.Rules,
            allowedSolutionDependencies: [SolutionAssemblies.ContractsName, SolutionAssemblies.BattleCoreName]);

        TestResult sessionDependencyResult = Types.InAssembly(SolutionAssemblies.Rules)
            .ShouldNot()
            .HaveDependencyOnAny($"{SolutionAssemblies.BattleCoreName}.Session", $"{SolutionAssemblies.BattleCoreName}.Execution")
            .GetResult();

        Assert.True(
            sessionDependencyResult.IsSuccessful,
            $"{SolutionAssemblies.RulesName} must not depend on {SolutionAssemblies.BattleCoreName}.Session or Execution. " +
            $"Failing types: {FormatFailingTypes(sessionDependencyResult)}");
    }

    [Fact]
    public void DomainAndContractAssemblies_ShouldNotDependOnFileSystemOrNetworkIo()
    {
        string[] forbiddenIoTypes =
        [
            "System.Net.Http",
            "System.Net.Sockets",
            "System.IO.File",
            "System.IO.Directory",
        ];

        foreach (Assembly assembly in SolutionAssemblies.AllDomainAndContractAssemblies)
        {
            string assemblyName = assembly.GetName().Name ?? assembly.FullName ?? "Unknown";
            TestResult result = Types.InAssembly(assembly)
                .ShouldNot()
                .HaveDependencyOnAny(forbiddenIoTypes)
                .GetResult();

            Assert.True(
                result.IsSuccessful,
                $"{assemblyName} must not depend on file system or network I/O. Failing types: {FormatFailingTypes(result)}");
        }
    }

    [Fact]
    public void DomainAndContractProjects_ShouldNotReferenceExternalNuGetPackages()
    {
        string repoRoot = SolutionAssemblies.FindRepositoryRoot();
        string[] domainProjects =
        [
            SolutionAssemblies.ContractsName,
            SolutionAssemblies.BattleCoreName,
            SolutionAssemblies.RulesName,
            SolutionAssemblies.TournamentName,
        ];

        foreach (string projectName in domainProjects)
        {
            string csprojPath = Path.Combine(repoRoot, "src", projectName, $"{projectName}.csproj");
            Assert.True(File.Exists(csprojPath), $"Expected project file not found: {csprojPath}");

            XDocument document = XDocument.Load(csprojPath);
            string[] packages = document
                .Descendants("PackageReference")
                .Select(static element => element.Attribute("Include")?.Value ?? "(unnamed)")
                .ToArray();

            Assert.True(
                packages.Length == 0,
                $"Pure domain/contract project '{projectName}.csproj' must not reference external NuGet packages: {string.Join(", ", packages)}");
        }
    }

    [Fact]
    public void DomainAndContractAssemblies_ShouldNotDependOnSystemConsole()
    {
        foreach (Assembly assembly in SolutionAssemblies.AllDomainAndContractAssemblies)
        {
            string assemblyName = assembly.GetName().Name ?? assembly.FullName ?? "Unknown";

            bool referencesConsoleAssembly = assembly
                .GetReferencedAssemblies()
                .Any(static reference => string.Equals(reference.Name, "System.Console", StringComparison.Ordinal));

            Assert.False(
                referencesConsoleAssembly,
                $"{assemblyName} must not reference System.Console assembly (including inside lambdas or async state machines).");

            TestResult result = Types.InAssembly(assembly)
                .ShouldNot()
                .HaveDependencyOn("System.Console")
                .GetResult();

            Assert.True(
                result.IsSuccessful,
                $"{assemblyName} must not depend on System.Console. Failing types: {FormatFailingTypes(result)}");
        }
    }

    private static void AssertAllowedSolutionDependencies(
        Assembly sourceAssembly,
        string[] allowedSolutionDependencies)
    {
        string sourceName = sourceAssembly.GetName().Name
            ?? throw new InvalidOperationException("Assembly name cannot be null.");

        HashSet<string> allowed = allowedSolutionDependencies.ToHashSet(StringComparer.Ordinal);

        // 1. Project file (.csproj) check: catches even unused <ProjectReference> entries removed by the compiler.
        AssertCsprojProjectReferences(sourceName, allowed);

        // 2. Compiled AssemblyRef metadata check (allowlist over all SpaceBattle.* references).
        string[] disallowedAssemblyRefs = sourceAssembly
            .GetReferencedAssemblies()
            .Select(static reference => reference.Name)
            .Where(static name => !string.IsNullOrWhiteSpace(name) && name.StartsWith("SpaceBattle.", StringComparison.Ordinal))
            .Cast<string>()
            .Where(name => !allowed.Contains(name))
            .ToArray();

        Assert.True(
            disallowedAssemblyRefs.Length == 0,
            $"Assembly '{sourceName}' has disallowed SpaceBattle.* assembly references: {string.Join(", ", disallowedAssemblyRefs)}");

        // 3. IL type-dependency check via NetArchTest against all other known solution assemblies.
        string[] forbiddenKnownAssemblies = SolutionAssemblies.AllSolutionAssemblyNames
            .Where(name => !string.Equals(name, sourceName, StringComparison.Ordinal) && !allowed.Contains(name))
            .ToArray();

        if (forbiddenKnownAssemblies.Length > 0)
        {
            TestResult result = Types.InAssembly(sourceAssembly)
                .ShouldNot()
                .HaveDependencyOnAny(forbiddenKnownAssemblies)
                .GetResult();

            Assert.True(
                result.IsSuccessful,
                $"Assembly '{sourceName}' has forbidden type dependencies: {FormatFailingTypes(result)}");
        }
    }

    private static void AssertCsprojProjectReferences(string sourceName, HashSet<string> allowed)
    {
        string repoRoot = SolutionAssemblies.FindRepositoryRoot();
        string csprojPath = Path.Combine(repoRoot, "src", sourceName, $"{sourceName}.csproj");

        Assert.True(File.Exists(csprojPath), $"Expected project file not found: {csprojPath}");

        XDocument document = XDocument.Load(csprojPath);
        string[] projectReferences = document
            .Descendants("ProjectReference")
            .Select(static element => element.Attribute("Include")?.Value)
            .Where(static include => !string.IsNullOrWhiteSpace(include))
            .Select(static include => Path.GetFileNameWithoutExtension(include!.Replace('\\', Path.DirectorySeparatorChar)))
            .Where(static name => !string.IsNullOrWhiteSpace(name))
            .Cast<string>()
            .ToArray();

        string[] disallowedProjectRefs = projectReferences
            .Where(name => !allowed.Contains(name))
            .ToArray();

        Assert.True(
            disallowedProjectRefs.Length == 0,
            $"Project '{sourceName}.csproj' has disallowed <ProjectReference> entries: {string.Join(", ", disallowedProjectRefs)}");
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
