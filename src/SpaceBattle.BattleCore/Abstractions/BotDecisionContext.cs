using System.Collections.ObjectModel;
using System.Text.Json.Serialization;
using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.BattleCore.Abstractions;

/// <summary>
/// Immutable per-tick tactical context supplied to <see cref="IBotCommandSource"/> implementations.
/// </summary>
public sealed class BotDecisionContext
{
    [JsonConstructor]
    public BotDecisionContext(
        FleetId fleetId,
        int tickNumber,
        SectorBounds sectorBounds,
        IReadOnlyList<ShipTelemetry> friendlyShips,
        IReadOnlyList<ShipTelemetry> visibleEnemyShips,
        IReadOnlyList<MissileTelemetry> visibleMissiles)
    {
        if (fleetId.IsEmpty)
        {
            throw new ArgumentException("FleetId cannot be empty.", nameof(fleetId));
        }

        if (tickNumber < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tickNumber), tickNumber, "TickNumber cannot be negative.");
        }

        if (!sectorBounds.IsInitialized)
        {
            throw new ArgumentException("SectorBounds must be initialized.", nameof(sectorBounds));
        }

        FleetId = fleetId;
        TickNumber = tickNumber;
        SectorBounds = sectorBounds;
        FriendlyShips = CopyReadOnly(friendlyShips, nameof(friendlyShips));
        VisibleEnemyShips = CopyReadOnly(visibleEnemyShips, nameof(visibleEnemyShips));
        VisibleMissiles = CopyReadOnly(visibleMissiles, nameof(visibleMissiles));
    }

    public FleetId FleetId { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int TickNumber { get; }

    public SectorBounds SectorBounds { get; }

    public IReadOnlyList<ShipTelemetry> FriendlyShips { get; }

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
