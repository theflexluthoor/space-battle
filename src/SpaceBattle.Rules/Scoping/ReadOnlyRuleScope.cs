using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;

namespace SpaceBattle.Rules.Scoping;

/// <summary>
/// Thread-safe immutable <see cref="IRuleScope"/> backed by a <see cref="FrozenDictionary{TKey, TValue}"/>
/// for Copy-on-Write shared rule layers published behind <see cref="HotSwapProxyRuleScope"/> (PRAC04).
/// </summary>
public sealed class ReadOnlyRuleScope : IRuleScope
{
    private readonly FrozenDictionary<string, Func<object?[], object>> _factories;

    public ReadOnlyRuleScope(
        string name,
        IRuleScope? parent,
        IReadOnlyDictionary<string, Func<object?[], object>> factories)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(factories);

        Dictionary<string, Func<object?[], object>> normalized = new(factories.Count, StringComparer.Ordinal);
        foreach (KeyValuePair<string, Func<object?[], object>> pair in factories)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(pair.Key);
            ArgumentNullException.ThrowIfNull(pair.Value);
            normalized[pair.Key.Trim()] = pair.Value;
        }

        Name = name.Trim();
        Parent = parent;
        _factories = normalized.ToFrozenDictionary(StringComparer.Ordinal);
    }

    internal ReadOnlyRuleScope(
        string name,
        IRuleScope? parent,
        FrozenDictionary<string, Func<object?[], object>> factories)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        Name = name.Trim();
        Parent = parent;
        _factories = factories;
    }

    public string Name { get; }

    public IRuleScope? Parent { get; }

    public bool TryGetFactory(string key, [NotNullWhen(true)] out Func<object?[], object>? factory)
    {
        return _factories.TryGetValue(key, out factory);
    }
}
