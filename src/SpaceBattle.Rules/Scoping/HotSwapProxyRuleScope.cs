using System.Diagnostics.CodeAnalysis;

namespace SpaceBattle.Rules.Scoping;

/// <summary>
/// Lock-free intermediary proxy scope enabling atomic Copy-on-Write hot reload of shared rule layers
/// for all running battle sessions simultaneously via a single <see cref="Volatile.Write{T}(ref T, T)"/> swap (PRAC04).
/// </summary>
public sealed class HotSwapProxyRuleScope : IRuleScope
{
    private static readonly Lock SwapGraphLock = new();
    private IRuleScope _target;

    public HotSwapProxyRuleScope(string name, IRuleScope initialTarget)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(initialTarget);

        Name = name.Trim();
        _target = initialTarget;
    }

    public string Name { get; }

    public IRuleScope Parent => Volatile.Read(ref _target);

    public void SwapTarget(IRuleScope newTarget)
    {
        ArgumentNullException.ThrowIfNull(newTarget);

        using (SwapGraphLock.EnterScope())
        {
            HashSet<IRuleScope> visited = new(ReferenceEqualityComparer.Instance);
            for (IRuleScope? cursor = newTarget; cursor is not null; cursor = cursor.Parent)
            {
                if (ReferenceEquals(cursor, this) || !visited.Add(cursor))
                {
                    throw new ArgumentException(
                        "HotSwapProxyRuleScope target would create a cycle in the scope hierarchy.",
                        nameof(newTarget));
                }
            }

            Volatile.Write(ref _target, newTarget);
        }
    }

    public bool TryGetFactory(string key, [NotNullWhen(true)] out Func<object?[], object>? factory)
    {
        factory = null;
        return false;
    }
}
