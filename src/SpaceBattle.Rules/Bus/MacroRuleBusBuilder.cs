namespace SpaceBattle.Rules.Bus;

/// <summary>
/// Composite Builder forwarding <see cref="AddPlugin"/> to an ordered collection of <see cref="IRuleBusBuilder"/>
/// instances without requiring <c>Build()</c> on the interface (LSP + Composite Builder, PRAC05, LEC07).
/// </summary>
public sealed class MacroRuleBusBuilder : IRuleBusBuilder
{
    private readonly IRuleBusBuilder[] _builders;

    public MacroRuleBusBuilder(IEnumerable<IRuleBusBuilder> builders)
    {
        ArgumentNullException.ThrowIfNull(builders);

        IRuleBusBuilder[] materialized = builders.ToArray();
        if (materialized.Length == 0)
        {
            throw new ArgumentException("MacroRuleBusBuilder requires at least one inner builder.", nameof(builders));
        }

        for (int index = 0; index < materialized.Length; index++)
        {
            if (materialized[index] is null)
            {
                throw new ArgumentException("Inner builders collection cannot contain null elements.", nameof(builders));
            }
        }

        _builders = materialized;
    }

    public int BuilderCount => _builders.Length;

    public IRuleBusBuilder AddPlugin(IRulePlugin plugin)
    {
        for (int index = 0; index < _builders.Length; index++)
        {
            _ = _builders[index].AddPlugin(plugin);
        }

        return this;
    }
}
