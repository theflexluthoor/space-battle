using System.Collections.ObjectModel;
using System.Text.Json.Serialization;

using SpaceBattle.BattleCore.Abstractions;
using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.BattleCore.Policies;

/// <summary>
/// Immutable canonically ordered radar visibility projection for a single fleet (Flow 3.12).
/// </summary>
public sealed record FleetVisibilitySnapshot
{
    [JsonConstructor]
    public FleetVisibilitySnapshot(
        FleetId observerFleetId,
        int computedAtTick,
        IReadOnlyList<ShipTelemetry> visibleEnemyShips,
        IReadOnlyList<MissileTelemetry> visibleMissiles)
    {
        if (observerFleetId.IsEmpty)
        {
            throw new ArgumentException("ObserverFleetId cannot be empty.", nameof(observerFleetId));
        }

        if (computedAtTick < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(computedAtTick),
                computedAtTick,
                "ComputedAtTick cannot be negative.");
        }

        ObserverFleetId = observerFleetId;
        ComputedAtTick = computedAtTick;
        VisibleEnemyShips = CopyReadOnly(visibleEnemyShips, nameof(visibleEnemyShips));
        VisibleMissiles = CopyReadOnly(visibleMissiles, nameof(visibleMissiles));
    }

    public FleetId ObserverFleetId { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int ComputedAtTick { get; }

    public IReadOnlyList<ShipTelemetry> VisibleEnemyShips { get; }

    public IReadOnlyList<MissileTelemetry> VisibleMissiles { get; }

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
