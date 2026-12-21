using System.Collections.Concurrent;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using SpaceBattle.BattleCore.Abstractions;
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

    private static readonly HashSet<string> ForbiddenBuilderInterfaceMethods = new(StringComparer.Ordinal)
    {
        "Build",
        "GetResult",
    };

    private static readonly HashSet<(string DeclaringType, string MemberName)> ForbiddenAmbientMembers =
    [
        ("System.DateTime", "get_Now"),
        ("System.DateTime", "get_UtcNow"),
        ("System.DateTimeOffset", "get_Now"),
        ("System.DateTimeOffset", "get_UtcNow"),
        ("System.Random", "get_Shared"),
        ("System.TimeProvider", "get_System"),
        ("System.Environment", "get_TickCount"),
        ("System.Environment", "get_TickCount64"),
        ("System.Diagnostics.Stopwatch", "GetTimestamp"),
    ];

    private static readonly HashSet<Type> ForbiddenMutableStaticCollectionDefinitions =
    [
        typeof(Dictionary<,>),
        typeof(SortedDictionary<,>),
        typeof(List<>),
        typeof(LinkedList<>),
        typeof(HashSet<>),
        typeof(SortedSet<>),
        typeof(Queue<>),
        typeof(PriorityQueue<,>),
        typeof(Stack<>),
        typeof(System.Collections.ObjectModel.Collection<>),
        typeof(ConcurrentDictionary<,>),
        typeof(ConcurrentQueue<>),
        typeof(ConcurrentStack<>),
        typeof(ConcurrentBag<>),
    ];

    [Fact]
    public void DomainAndContractEvents_ShouldBeSealedClassesEndingWithEvent()
    {
        List<string> violations = [];

        foreach (Assembly assembly in SolutionAssemblies.AllDomainAndContractAssemblies)
        {
            IEnumerable<Type> eventTypes = assembly.GetTypes()
                .Where(static t => IsUserDeclaredType(t)
                    && !t.IsInterface
                    && !t.IsAbstract
                    && (typeof(IDomainEvent).IsAssignableFrom(t) || typeof(IIntegrationEvent).IsAssignableFrom(t)));

            foreach (Type eventType in eventTypes)
            {
                if (!eventType.IsClass || !eventType.IsSealed)
                {
                    violations.Add($"{eventType.FullName} (must be a sealed class)");
                }

                string cleanName = StripGenericArity(eventType.Name);
                if (!cleanName.EndsWith("Event", StringComparison.Ordinal))
                {
                    violations.Add($"{eventType.FullName} (must end with 'Event')");
                }
            }
        }

        Assert.Empty(violations);
    }

    [Fact]
    public void DomainAndIntegrationEvents_ShouldBeImmutable()
    {
        List<string> violations = [];

        foreach (Assembly assembly in SolutionAssemblies.AllDomainAndContractAssemblies)
        {
            IEnumerable<Type> eventTypes = assembly.GetTypes()
                .Where(static t => IsUserDeclaredType(t)
                    && !t.IsInterface
                    && !t.IsAbstract
                    && (typeof(IDomainEvent).IsAssignableFrom(t) || typeof(IIntegrationEvent).IsAssignableFrom(t)));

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
                        violations.Add($"{eventType.FullName}.{property.Name} (mutable public setter)");
                    }
                }

                foreach (FieldInfo field in eventType.GetFields(BindingFlags.Public | BindingFlags.Instance))
                {
                    if (!field.IsInitOnly)
                    {
                        violations.Add($"{eventType.FullName}.{field.Name} (mutable public field)");
                    }
                }
            }
        }

        Assert.Empty(violations);
    }

    [Fact]
    public void StronglyTypedIdentifiers_ShouldBeReadOnlyComparableEquatableValueTypes()
    {
        Type[] identifierTypes = SolutionAssemblies.Contracts
            .GetTypes()
            .Where(static t => t.IsPublic && string.Equals(t.Namespace, "SpaceBattle.Contracts.Identifiers", StringComparison.Ordinal))
            .ToArray();

        Assert.NotEmpty(identifierTypes);

        foreach (Type idType in identifierTypes)
        {
            Assert.False(idType.IsGenericTypeDefinition, $"{idType.Name} must not be an open generic type.");
            Assert.True(idType.IsValueType, $"{idType.Name} must be a value type (struct).");
            Assert.True(
                idType.IsDefined(typeof(IsReadOnlyAttribute), inherit: false),
                $"{idType.Name} must be a readonly struct.");

            Type comparableInterface = typeof(IComparable<>).MakeGenericType(idType);
            Assert.True(
                comparableInterface.IsAssignableFrom(idType),
                $"{idType.Name} must implement IComparable<{idType.Name}> for deterministic ordering.");

            Type equatableInterface = typeof(IEquatable<>).MakeGenericType(idType);
            Assert.True(
                equatableInterface.IsAssignableFrom(idType),
                $"{idType.Name} must implement IEquatable<{idType.Name}> to avoid boxing.");
        }
    }

    [Fact]
    public void AllSolutionTypes_ShouldNotImplementClassicGoFSingleton()
    {
        List<string> violations = [];

        foreach (Assembly assembly in SolutionAssemblies.AllSolutionAssemblies)
        {
            IEnumerable<Type> userTypes = assembly.GetTypes().Where(IsUserDeclaredType);

            foreach (Type type in userTypes)
            {
                const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly;

                foreach (PropertyInfo prop in type.GetProperties(flags))
                {
                    MethodInfo? accessor = prop.GetMethod ?? prop.SetMethod;
                    if (accessor is null || (!accessor.IsPublic && !accessor.IsAssembly))
                    {
                        continue;
                    }

                    if (ForbiddenSingletonMemberNames.Contains(prop.Name))
                    {
                        violations.Add($"{type.FullName}.{prop.Name} (static property)");
                    }
                }

                foreach (FieldInfo field in type.GetFields(flags))
                {
                    if (!field.IsPublic && !field.IsAssembly)
                    {
                        continue;
                    }

                    if (ForbiddenSingletonMemberNames.Contains(field.Name))
                    {
                        violations.Add($"{type.FullName}.{field.Name} (static field)");
                    }
                }

                foreach (MethodInfo method in type.GetMethods(flags))
                {
                    if ((method.IsPublic || method.IsAssembly)
                        && string.Equals(method.Name, "GetInstance", StringComparison.Ordinal))
                    {
                        violations.Add($"{type.FullName}.{method.Name}() (static factory singleton)");
                    }
                }
            }
        }

        Assert.Empty(violations);
    }

    [Fact]
    public void AllSolutionTypes_ShouldNotContainMutableStaticFields()
    {
        List<string> violations = [];

        foreach (Assembly assembly in SolutionAssemblies.AllSolutionAssemblies)
        {
            IEnumerable<Type> userTypes = assembly.GetTypes().Where(IsUserDeclaredType);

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
    public void DomainAndContractTypes_ShouldResideInAssemblyNamespace()
    {
        List<string> violations = [];

        foreach (Assembly assembly in SolutionAssemblies.AllDomainAndContractAssemblies)
        {
            string assemblyName = assembly.GetName().Name
                ?? throw new InvalidOperationException("Assembly name cannot be null.");

            foreach (Type type in assembly.GetTypes().Where(IsUserDeclaredType))
            {
                string? ns = type.Namespace;
                bool matchesNamespace = ns is not null
                    && (string.Equals(ns, assemblyName, StringComparison.Ordinal)
                        || ns.StartsWith($"{assemblyName}.", StringComparison.Ordinal));

                if (!matchesNamespace)
                {
                    violations.Add($"{assemblyName}: {type.FullName}");
                }
            }
        }

        Assert.Empty(violations);
    }

    [Fact]
    public void Interfaces_ShouldStartWithCapitalIAndUpperNextChar()
    {
        List<string> violations = [];

        foreach (Assembly assembly in SolutionAssemblies.AllSolutionAssemblies)
        {
            foreach (Type iface in assembly.GetTypes().Where(static t => IsUserDeclaredType(t) && t.IsInterface))
            {
                string cleanName = StripGenericArity(iface.Name);
                if (cleanName.Length < 2 || cleanName[0] != 'I' || !char.IsUpper(cleanName[1]))
                {
                    violations.Add($"{iface.FullName}");
                }
            }
        }

        Assert.Empty(violations);
    }

    [Fact]
    public void BuilderInterfaces_ShouldNotDeclareBuildOrGetResultMethods()
    {
        List<Type> builderInterfaces = [];
        List<string> violations = [];

        foreach (Assembly assembly in SolutionAssemblies.AllSolutionAssemblies)
        {
            foreach (Type iface in assembly.GetTypes().Where(static t => IsUserDeclaredType(t) && t.IsInterface))
            {
                string cleanName = StripGenericArity(iface.Name);
                if (!cleanName.EndsWith("Builder", StringComparison.Ordinal))
                {
                    continue;
                }

                builderInterfaces.Add(iface);

                foreach (MethodInfo method in iface.GetMethods(BindingFlags.Public | BindingFlags.Instance))
                {
                    if (ForbiddenBuilderInterfaceMethods.Contains(method.Name))
                    {
                        violations.Add($"{iface.FullName}.{method.Name}()");
                    }
                }
            }
        }

        Assert.NotEmpty(builderInterfaces);
        Assert.Empty(violations);
    }

    [Fact]
    public void DomainAndContractAssemblies_ShouldNotUseAmbientClockOrSharedRandom()
    {
        List<string> violations = [];

        foreach (Assembly assembly in SolutionAssemblies.AllDomainAndContractAssemblies)
        {
            string assemblyName = assembly.GetName().Name ?? assembly.FullName ?? "Unknown";

            using FileStream stream = File.OpenRead(assembly.Location);
            using PEReader peReader = new(stream);
            MetadataReader reader = peReader.GetMetadataReader();

            foreach (MemberReferenceHandle handle in reader.MemberReferences)
            {
                MemberReference memberRef = reader.GetMemberReference(handle);
                string memberName = reader.GetString(memberRef.Name);

                if (memberRef.Parent.Kind != HandleKind.TypeReference)
                {
                    continue;
                }

                TypeReference typeRef = reader.GetTypeReference((TypeReferenceHandle)memberRef.Parent);
                string declaringNamespace = reader.GetString(typeRef.Namespace);
                string declaringName = reader.GetString(typeRef.Name);
                string fullTypeName = string.IsNullOrEmpty(declaringNamespace)
                    ? declaringName
                    : $"{declaringNamespace}.{declaringName}";

                if (ForbiddenAmbientMembers.Contains((fullTypeName, memberName)))
                {
                    violations.Add($"{assemblyName} calls {fullTypeName}.{memberName}");
                }
                else if (string.Equals(fullTypeName, "System.Random", StringComparison.Ordinal)
                    && string.Equals(memberName, ".ctor", StringComparison.Ordinal))
                {
                    // Parameterless new Random() signature in ECMA-335 metadata is [0x20 (HASTHIS), 0x00 (0 params), 0x01 (VOID)].
                    byte[] signatureBytes = reader.GetBlobBytes(memberRef.Signature);
                    if (signatureBytes.Length == 3 && signatureBytes[1] == 0x00)
                    {
                        violations.Add($"{assemblyName} calls parameterless System.Random..ctor()");
                    }
                }
            }
        }

        Assert.Empty(violations);
    }

    [Fact]
    public void AllSolutionTypes_ShouldNotContainMutableStaticCollectionFields()
    {
        List<string> violations = [];

        foreach (Assembly assembly in SolutionAssemblies.AllSolutionAssemblies)
        {
            foreach (Type type in assembly.GetTypes().Where(IsUserDeclaredType))
            {
                FieldInfo[] staticFields = type.GetFields(
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly);

                foreach (FieldInfo field in staticFields)
                {
                    Type fieldType = field.FieldType;
                    if (fieldType.IsArray
                        || (fieldType.IsGenericType
                            && ForbiddenMutableStaticCollectionDefinitions.Contains(fieldType.GetGenericTypeDefinition())))
                    {
                        violations.Add($"{type.FullName}.{field.Name} ({fieldType.Name})");
                    }
                }
            }
        }

        Assert.Empty(violations);
    }

    [Fact]
    public void AllBattleCoreCommands_ShouldBeCoveredByJsonDerivedTypeOnIBattleCommand()
    {
        HashSet<Type> declaredDerivedTypes = typeof(IBattleCommand)
            .GetCustomAttributes<JsonDerivedTypeAttribute>(inherit: false)
            .Select(static attr => attr.DerivedType)
            .ToHashSet();

        Type[] concreteCommands = SolutionAssemblies.BattleCore
            .GetTypes()
            .Where(static t => IsUserDeclaredType(t)
                && !t.IsAbstract
                && !t.IsInterface
                && typeof(IBattleCommand).IsAssignableFrom(t))
            .ToArray();

        Assert.NotEmpty(concreteCommands);
        string[] missing = concreteCommands
            .Where(t => !declaredDerivedTypes.Contains(t))
            .Select(static t => t.FullName ?? t.Name)
            .ToArray();

        Assert.True(
            missing.Length == 0,
            $"Every concrete BattleCore IBattleCommand must be listed in [JsonDerivedType] on IBattleCommand. Missing: {string.Join(", ", missing)}");
    }

    [Fact]
    public void AllProductionSourceFiles_ShouldNotContainExecutableSwitchStatements()
    {
        string repoRoot = SolutionAssemblies.FindRepositoryRoot();
        string srcRoot = Path.Combine(repoRoot, "src");
        Assert.True(Directory.Exists(srcRoot), $"Source root not found: {srcRoot}");

        Regex switchRegex = new(@"\bswitch\s*[\(\{]", RegexOptions.Compiled);
        List<string> violations = [];

        foreach (string filePath in Directory.EnumerateFiles(srcRoot, "*.cs", SearchOption.AllDirectories))
        {
            if (filePath.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                || filePath.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string[] lines = File.ReadAllLines(filePath);
            bool insideRawString = false;
            bool insideBlockComment = false;
            for (int i = 0; i < lines.Length; i++)
            {
                string trimmed = lines[i].Trim();
                int tripleQuotes = CountOccurrences(trimmed, "\"\"\"");
                if (tripleQuotes > 0)
                {
                    if ((tripleQuotes % 2) != 0)
                    {
                        insideRawString = !insideRawString;
                    }

                    continue;
                }

                if (insideRawString)
                {
                    continue;
                }

                if (insideBlockComment)
                {
                    if (trimmed.Contains("*/", StringComparison.Ordinal))
                    {
                        insideBlockComment = false;
                    }

                    continue;
                }

                if (trimmed.StartsWith("/*", StringComparison.Ordinal))
                {
                    if (!trimmed.Contains("*/", StringComparison.Ordinal))
                    {
                        insideBlockComment = true;
                    }

                    continue;
                }

                if (trimmed.StartsWith("//", StringComparison.Ordinal)
                    || trimmed.StartsWith('*'))
                {
                    continue;
                }

                if (switchRegex.IsMatch(trimmed))
                {
                    string relPath = Path.GetRelativePath(repoRoot, filePath);
                    violations.Add($"{relPath}:{i + 1}: {trimmed}");
                }
            }
        }

        Assert.Empty(violations);
    }

    private static bool IsUserDeclaredType(Type type)
    {
        return !type.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false)
            && !string.Equals(type.Name, "<Module>", StringComparison.Ordinal)
            && !type.Name.StartsWith('<');
    }

    private static int CountOccurrences(string text, string value)
    {
        int count = 0;
        int index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }

        return count;
    }

    private static string StripGenericArity(string typeName)
    {
        int backtickIndex = typeName.IndexOf('`', StringComparison.Ordinal);
        return backtickIndex >= 0 ? typeName[..backtickIndex] : typeName;
    }
}
