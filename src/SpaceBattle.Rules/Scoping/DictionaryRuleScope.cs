using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;

namespace SpaceBattle.Rules.Scoping;

/// <summary>
/// Single-threaded dictionary-backed <see cref="IRuleScope"/> designed for per-battle-session scopes
/// and Copy-on-Write shared rule layers without OS synchronization overhead (PRAC04).
/// </summary>
public sealed class DictionaryRuleScope : IMutableRuleScope
{
    private readonly Dictionary<string, Func<object?[], object>> _factories;

    public DictionaryRuleScope(string name, IRuleScope? parent = null)
        : this(name, parent, new Dictionary<string, Func<object?[], object>>(StringComparer.Ordinal))
    {
    }

    private DictionaryRuleScope(
        string name,
        IRuleScope? parent,
        Dictionary<string, Func<object?[], object>> factories)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        Name = name.Trim();
        Parent = parent;
        _factories = factories;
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

    public DictionaryRuleScope CloneWith(string newName, Action<DictionaryRuleScope> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);

        Dictionary<string, Func<object?[], object>> copied = new(_factories, StringComparer.Ordinal);
        DictionaryRuleScope clone = new(newName, Parent, copied);
        configure(clone);
        return clone;
    }

    public ReadOnlyRuleScope ToReadOnly(string? newName = null)
    {
        return new ReadOnlyRuleScope(
            newName ?? Name,
            Parent,
            _factories.ToFrozenDictionary(StringComparer.Ordinal));
    }
}
