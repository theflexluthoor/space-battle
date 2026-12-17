using System.Text.Json.Serialization;

using SpaceBattle.BattleCore.Abstractions;
using SpaceBattle.BattleCore.Policies;
using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.BattleCore.Session;

/// <summary>
/// Immutable frame-level Read Model projecting the complete battle sector state for observers (Context 6 boundary).
/// </summary>
public sealed record SectorRadarSnapshot
{
    [JsonConstructor]
    public SectorRadarSnapshot(
        SessionId sessionId,
        int tickNumber,
        BattleSessionStatus status,
        SectorBounds sectorBounds,
        IReadOnlyList<FleetTelemetrySnapshot> fleets,
        IReadOnlyList<MissileTelemetry> activeMissiles,
        BattleOutcomeEvaluation outcome)
    {
        if (sessionId.IsEmpty)
        {
            throw new ArgumentException("SessionId cannot be empty.", nameof(sessionId));
        }

        if (tickNumber < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tickNumber), tickNumber, "TickNumber cannot be negative.");
        }

        if (!Enum.IsDefined(status))
        {
            throw new ArgumentOutOfRangeException(nameof(status), status, "BattleSessionStatus must be a defined value.");
        }

        if (!sectorBounds.IsInitialized)
        {
            throw new ArgumentException("SectorBounds must be initialized.", nameof(sectorBounds));
        }

        ArgumentNullException.ThrowIfNull(outcome);

        SessionId = sessionId;
        TickNumber = tickNumber;
        Status = status;
        SectorBounds = sectorBounds;
        Fleets = FleetTelemetrySnapshot.CopyReadOnly(fleets, nameof(fleets));
        ActiveMissiles = FleetTelemetrySnapshot.CopyReadOnly(activeMissiles, nameof(activeMissiles));
        Outcome = outcome;
    }

    public SessionId SessionId { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int TickNumber { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public BattleSessionStatus Status { get; }

    public SectorBounds SectorBounds { get; }

    public IReadOnlyList<FleetTelemetrySnapshot> Fleets { get; }

    public IReadOnlyList<MissileTelemetry> ActiveMissiles { get; }

    public BattleOutcomeEvaluation Outcome { get; }
}
