using System.Diagnostics.CodeAnalysis;

namespace SpaceBattle.Rules.Scoping;

/// <summary>
/// Hierarchical dependency resolution scope enabling per-session rule overrides and polymorphic IoC resolution (PRAC04).
/// </summary>
public interface IRuleScope
{
    string Name { get; }

    IRuleScope? Parent { get; }

    bool TryGetFactory(string key, [NotNullWhen(true)] out Func<object?[], object>? factory);
}
