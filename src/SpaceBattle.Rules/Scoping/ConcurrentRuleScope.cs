using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;

namespace SpaceBattle.Rules.Scoping;

/// <summary>
/// Thread-safe <see cref="IRuleScope"/> backed by <see cref="ConcurrentDictionary{TKey, TValue}"/>
/// for the shared system root scope accessed across worker threads (PRAC04).
/// </summary>
public sealed class ConcurrentRuleScope : IMutableRuleScope
{
    private readonly ConcurrentDictionary<string, Func<object?[], object>> _factories = new(StringComparer.Ordinal);

    public ConcurrentRuleScope(string name, IRuleScope? parent = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        Name = name.Trim();
        Parent = parent;
    }

    public string Name { get; }

    public IRuleScope? Parent { get; }

    public void Register(string key, Func<object?[], object> factory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(factory);

        _factories[key.Trim()] = factory;
    }

    public bool TryGetFactory(string key, [NotNullWhen(true)] out Func<object?[], object>? factory)
    {
        return _factories.TryGetValue(key, out factory);
    }
}
