using System.Reflection;
using System.Runtime.CompilerServices;
using NetArchTest.Rules;
using SpaceBattle.Contracts.Events;

namespace SpaceBattle.Architecture.Tests;

public sealed class DomainConventionsTests
{
    private static readonly HashSet<string> ForbiddenSingletonMemberNames = new(StringComparer.Ordinal)
    {
        "Instance",
        "Singleton",
        "Current",
        "Shared",
    };

    [Fact]
    public void DomainAndIntegrationEvents_ShouldBeSealedAndEndWithEvent()
    {
        foreach (Assembly assembly in SolutionAssemblies.AllDomainAndContractAssemblies)
        {
            TestResult domainEventResult = Types.InAssembly(assembly)
                .That()
                .ImplementInterface(typeof(IDomainEvent))
                .And()
                .AreClasses()
                .Should()
                .BeSealed()
                .And()
                .HaveNameEndingWith("Event", StringComparison.Ordinal)
                .GetResult();

            Assert.True(
                domainEventResult.IsSuccessful,
                $"Invalid IDomainEvent types in {assembly.GetName().Name}: {FormatFailingTypes(domainEventResult)}");

            TestResult integrationEventResult = Types.InAssembly(assembly)
                .That()
                .ImplementInterface(typeof(IIntegrationEvent))
                .And()
                .AreClasses()
                .Should()
                .BeSealed()
                .And()
                .HaveNameEndingWith("Event", StringComparison.Ordinal)
                .GetResult();

            Assert.True(
                integrationEventResult.IsSuccessful,
                $"Invalid IIntegrationEvent types in {assembly.GetName().Name}: {FormatFailingTypes(integrationEventResult)}");
        }
    }

    [Fact]
    public void DomainAndIntegrationEvents_ShouldNotHaveMutablePublicSetters()
    {
        List<string> violations = [];

        foreach (Assembly assembly in SolutionAssemblies.AllDomainAndContractAssemblies)
        {
            IEnumerable<Type> eventTypes = assembly.GetTypes()
                .Where(static t => t.IsClass && !t.IsAbstract &&
                    (typeof(IDomainEvent).IsAssignableFrom(t) || typeof(IIntegrationEvent).IsAssignableFrom(t)));

            foreach (Type eventType in eventTypes)
            {
                foreach (PropertyInfo property in eventType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
                {
                    MethodInfo? setter = property.SetMethod;
                    if (setter is null || !setter.IsPublic)
                    {
                        continue;
                    }

                    bool isInitOnly = setter.ReturnParameter
                        .GetRequiredCustomModifiers()
                        .Contains(typeof(IsExternalInit));

                    if (!isInitOnly)
                    {
                        violations.Add($"{eventType.FullName}.{property.Name}");
                    }
                }
            }
        }

        Assert.Empty(violations);
    }

    [Fact]
    public void StronglyTypedIdentifiers_ShouldBeReadOnlyComparableValueTypes()
    {
        Type[] identifierTypes = SolutionAssemblies.Contracts
            .GetTypes()
            .Where(static t => t.IsPublic && string.Equals(t.Namespace, "SpaceBattle.Contracts.Identifiers", StringComparison.Ordinal))
            .ToArray();

        Assert.NotEmpty(identifierTypes);

        foreach (Type idType in identifierTypes)
        {
            Assert.True(idType.IsValueType, $"{idType.Name} must be a value type (struct).");
            Assert.True(
                idType.IsDefined(typeof(IsReadOnlyAttribute), inherit: false),
                $"{idType.Name} must be a readonly struct.");

            Type comparableInterface = typeof(IComparable<>).MakeGenericType(idType);
            Assert.True(
                comparableInterface.IsAssignableFrom(idType),
                $"{idType.Name} must implement IComparable<{idType.Name}> for deterministic ordering.");
        }
    }

    [Fact]
    public void DomainAndContractClasses_ShouldNotImplementClassicGoFSingleton()
    {
        List<string> violations = [];

        foreach (Assembly assembly in SolutionAssemblies.AllDomainAndContractAssemblies)
        {
            IEnumerable<Type> classes = assembly.GetTypes()
                .Where(static t => t.IsClass && IsSolutionType(t));

            foreach (Type type in classes)
            {
                const BindingFlags flags = BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly;

                foreach (PropertyInfo prop in type.GetProperties(flags))
                {
                    if (ForbiddenSingletonMemberNames.Contains(prop.Name) && prop.PropertyType.IsAssignableFrom(type))
                    {
                        violations.Add($"{type.FullName}.{prop.Name} (static property)");
                    }
                }

                foreach (FieldInfo field in type.GetFields(flags))
                {
                    if (ForbiddenSingletonMemberNames.Contains(field.Name) && field.FieldType.IsAssignableFrom(type))
                    {
                        violations.Add($"{type.FullName}.{field.Name} (static field)");
                    }
                }
            }
        }

        Assert.Empty(violations);
    }

    [Fact]
    public void DomainAndContractAssemblies_ShouldNotContainMutableStaticFields()
    {
        List<string> violations = [];

        foreach (Assembly assembly in SolutionAssemblies.AllDomainAndContractAssemblies)
        {
            IEnumerable<Type> userTypes = assembly.GetTypes()
                .Where(IsSolutionType);

            foreach (Type type in userTypes)
            {
                FieldInfo[] staticFields = type.GetFields(
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly);

                foreach (FieldInfo field in staticFields)
                {
                    if (field.IsInitOnly || field.IsLiteral)
                    {
                        continue;
                    }

                    violations.Add($"{type.FullName}.{field.Name}");
                }
            }
        }

        Assert.Empty(violations);
    }

    [Fact]
    public void Interfaces_ShouldStartWithCapitalI()
    {
        foreach (Assembly assembly in SolutionAssemblies.AllDomainAndContractAssemblies)
        {
            TestResult result = Types.InAssembly(assembly)
                .That()
                .AreInterfaces()
                .Should()
                .HaveNameStartingWith("I", StringComparison.Ordinal)
                .GetResult();

            Assert.True(
                result.IsSuccessful,
                $"Interfaces in {assembly.GetName().Name} must start with 'I': {FormatFailingTypes(result)}");
        }
    }

    private static bool IsSolutionType(Type type)
    {
        return !type.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false)
            && type.Namespace is not null
            && type.Namespace.StartsWith("SpaceBattle.", StringComparison.Ordinal);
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
