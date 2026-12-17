using SpaceBattle.BattleCore.Policies;
using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.BattleCore.Session;

/// <summary>
/// Immutable result produced by executing a single deterministic battle tick (Flows 3.1, 3.6).
/// </summary>
public sealed record TickExecutionReport
{
    public TickExecutionReport(
        SessionId sessionId,
        int tickNumber,
        BattleSessionStatus status,
        BattleOutcomeEvaluation outcome,
        SectorRadarSnapshot radarSnapshot,
        IReadOnlyList<IDomainEvent> tickEvents,
        BattleSessionCompletedEvent? completedEvent)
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

        ArgumentNullException.ThrowIfNull(outcome);
        ArgumentNullException.ThrowIfNull(radarSnapshot);

        SessionId = sessionId;
        TickNumber = tickNumber;
        Status = status;
        Outcome = outcome;
        RadarSnapshot = radarSnapshot;
        TickEvents = FleetTelemetrySnapshot.CopyReadOnly(tickEvents, nameof(tickEvents));
        CompletedEvent = completedEvent;
    }

    public SessionId SessionId { get; }

    public int TickNumber { get; }

    public BattleSessionStatus Status { get; }

    public BattleOutcomeEvaluation Outcome { get; }

    public SectorRadarSnapshot RadarSnapshot { get; }

    public IReadOnlyList<IDomainEvent> TickEvents { get; }

    public BattleSessionCompletedEvent? CompletedEvent { get; }
}
