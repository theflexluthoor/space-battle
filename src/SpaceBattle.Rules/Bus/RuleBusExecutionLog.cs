using System.Collections.ObjectModel;
using System.Text.Json.Serialization;

namespace SpaceBattle.Rules.Bus;

/// <summary>
/// Immutable Read Model snapshot of plugins attached to <see cref="RuleBus"/> and their execution trace (Flow 4.7).
/// </summary>
public sealed record RuleBusExecutionLog
{
    [JsonConstructor]
    public RuleBusExecutionLog(
        IReadOnlyList<RulePluginDescriptor> attachedPlugins,
        IReadOnlyList<RuleExecutionLogEntry> entries)
    {
        AttachedPlugins = CopyReadOnly(attachedPlugins, nameof(attachedPlugins));
        Entries = CopyReadOnly(entries, nameof(entries));
    }

    public IReadOnlyList<RulePluginDescriptor> AttachedPlugins { get; }

    public IReadOnlyList<RuleExecutionLogEntry> Entries { get; }

    private static ReadOnlyCollection<T> CopyReadOnly<T>(IReadOnlyList<T> source, string paramName)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(source, paramName);

        T[] copy = new T[source.Count];
        for (int i = 0; i < source.Count; i++)
        {
            T item = source[i];
            if (item is null)
            {
                throw new ArgumentException($"{paramName} cannot contain null elements.", paramName);
            }

            copy[i] = item;
        }

        return Array.AsReadOnly(copy);
    }
}
