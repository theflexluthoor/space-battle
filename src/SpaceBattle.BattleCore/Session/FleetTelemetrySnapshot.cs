using System.Collections.ObjectModel;
using System.Text.Json.Serialization;

using SpaceBattle.BattleCore.Abstractions;
using SpaceBattle.BattleCore.Policies;
using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.BattleCore.Session;

/// <summary>
/// Immutable per-fleet telemetry and sensor visibility snapshot for external observers (Context 6 Read Model).
/// </summary>
public sealed record FleetTelemetrySnapshot
{
    [JsonConstructor]
    public FleetTelemetrySnapshot(
        FleetId fleetId,
        PlayerId playerId,
        int aliveShipCount,
        int totalShipCount,
        bool isDestroyed,
        IReadOnlyList<ShipTelemetry> ships,
        FleetVisibilitySnapshot visibility)
    {
        if (fleetId.IsEmpty)
        {
            throw new ArgumentException("FleetId cannot be empty.", nameof(fleetId));
        }

        if (playerId.IsEmpty)
        {
            throw new ArgumentException("PlayerId cannot be empty.", nameof(playerId));
        }

        if (aliveShipCount < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(aliveShipCount),
                aliveShipCount,
                "AliveShipCount cannot be negative.");
        }

        if (totalShipCount < aliveShipCount)
        {
            throw new ArgumentOutOfRangeException(
                nameof(totalShipCount),
                totalShipCount,
                "TotalShipCount cannot be less than AliveShipCount.");
        }

        ArgumentNullException.ThrowIfNull(visibility);

        FleetId = fleetId;
        PlayerId = playerId;
        AliveShipCount = aliveShipCount;
        TotalShipCount = totalShipCount;
        IsDestroyed = isDestroyed;
        Ships = CopyReadOnly(ships, nameof(ships));
        Visibility = visibility;
    }

    public FleetId FleetId { get; }

    public PlayerId PlayerId { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int AliveShipCount { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int TotalShipCount { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public bool IsDestroyed { get; }

    public IReadOnlyList<ShipTelemetry> Ships { get; }

    public FleetVisibilitySnapshot Visibility { get; }

    internal static ReadOnlyCollection<T> CopyReadOnly<T>(IReadOnlyList<T> source, string paramName)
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
