using System.Diagnostics.CodeAnalysis;

namespace SpaceBattle.Rules.Scoping;

/// <summary>
/// Lock-free intermediary proxy scope enabling atomic Copy-on-Write hot reload of shared rule layers
/// for all running battle sessions simultaneously via a single <see cref="Volatile.Write{T}(ref T, T)"/> swap (PRAC04).
/// </summary>
public sealed class HotSwapProxyRuleScope : IRuleScope
{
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

        if (ReferenceEquals(newTarget, this))
        {
            throw new ArgumentException("HotSwapProxyRuleScope cannot target itself.", nameof(newTarget));
        }

        Volatile.Write(ref _target, newTarget);
    }

    public bool TryGetFactory(string key, [NotNullWhen(true)] out Func<object?[], object>? factory)
    {
        factory = null;
        return false;
    }
}
