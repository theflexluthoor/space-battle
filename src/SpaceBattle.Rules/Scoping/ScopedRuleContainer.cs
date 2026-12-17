using SpaceBattle.Contracts.Results;

namespace SpaceBattle.Rules.Scoping;

/// <summary>
/// Instance-based IoC container managing per-thread active <see cref="IRuleScope"/> via <see cref="ThreadLocal{T}"/>
/// without static mutable state or classic GoF Singleton (PRAC04, LEC06, DomainConventionsTests).
/// </summary>
public sealed class ScopedRuleContainer : IDisposable
{
    private readonly IRuleScope _rootScope;
    private readonly ThreadLocal<IRuleScope?> _currentScope = new();

    public ScopedRuleContainer(IRuleScope rootScope)
    {
        ArgumentNullException.ThrowIfNull(rootScope);
        _rootScope = rootScope;
    }

    public IRuleScope RootScope => _rootScope;

    public IRuleScope CurrentScope => _currentScope.Value ?? _rootScope;

    public IRuleScope SetCurrentScope(IRuleScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);

        IRuleScope previous = CurrentScope;
        _currentScope.Value = scope;
        return previous;
    }

    public DomainResult<TService> Resolve<TService>(string key, params object?[] args)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return DomainResult.Failure<TService>(
                "RuleScope.EmptyKey",
                "Dependency resolution key cannot be empty.");
        }

        string normalizedKey = key.Trim();
        HashSet<IRuleScope> visited = new(ReferenceEqualityComparer.Instance);
        IRuleScope? scope = CurrentScope;

        while (scope is not null)
        {
            if (!visited.Add(scope))
            {
                return DomainResult.Failure<TService>(
                    "RuleScope.CycleDetected",
                    $"Cyclic parent hierarchy detected while resolving '{normalizedKey}'.");
            }

            if (scope.TryGetFactory(normalizedKey, out Func<object?[], object>? factory))
            {
                object resolved = factory(args);
                if (resolved is TService typed)
                {
                    return DomainResult.Success(typed);
                }

                return DomainResult.Failure<TService>(
                    "RuleScope.TypeMismatch",
                    $"Dependency '{normalizedKey}' resolved to '{resolved?.GetType().Name ?? "null"}' instead of '{typeof(TService).Name}'.");
            }

            scope = scope.Parent;
        }

        return DomainResult.Failure<TService>(
            "RuleScope.DependencyNotFound",
            $"Dependency '{normalizedKey}' was not found in scope hierarchy starting at '{CurrentScope.Name}'.");
    }

    public void Dispose()
    {
        _currentScope.Dispose();
    }
}
