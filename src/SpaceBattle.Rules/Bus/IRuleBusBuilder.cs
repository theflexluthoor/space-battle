namespace SpaceBattle.Rules.Bus;

/// <summary>
/// Declarative builder interface for registering rule plugins into a <see cref="RuleBus"/> (Flow 4.7).
/// Intentionally omits Build/GetResult to preserve Builder polymorphism and composability (LSP).
/// </summary>
public interface IRuleBusBuilder
{
    IRuleBusBuilder AddPlugin(IRulePlugin plugin);
}
