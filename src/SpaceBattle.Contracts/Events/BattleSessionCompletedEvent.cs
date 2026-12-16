using System.Text.Json.Serialization;
using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.Contracts.Events;

/// <summary>
/// Integration event published by BattleCore (Context 3) when a battle finishes
/// and consumed by Tournament (Context 5) for idempotent rating recalculation.
/// </summary>
[JsonConverter(typeof(BattleSessionCompletedEventJsonConverter))]
public sealed record BattleSessionCompletedEvent : IIntegrationEvent
{
    private BattleSessionCompletedEvent(
        Guid eventId,
        DateTimeOffset occurredAtUtc,
        SessionId sessionId,
        SeasonId seasonId,
        PlayerId firstPlayerId,
        PlayerId secondPlayerId,
        BattleOutcome outcome,
        PlayerId? winnerId,
        bool isRated,
        int totalTicks)
    {
        EventId = eventId;
        OccurredAtUtc = occurredAtUtc;
        SessionId = sessionId;
        SeasonId = seasonId;
        FirstPlayerId = firstPlayerId;
        SecondPlayerId = secondPlayerId;
        Outcome = outcome;
        WinnerId = winnerId;
        IsRated = isRated;
        TotalTicks = totalTicks;
    }

    public Guid EventId { get; }

    public DateTimeOffset OccurredAtUtc { get; }

    public SessionId SessionId { get; }

    public SeasonId SeasonId { get; }

    public PlayerId FirstPlayerId { get; }

    public PlayerId SecondPlayerId { get; }

    public BattleOutcome Outcome { get; }

    public PlayerId? WinnerId { get; }

    [JsonIgnore]
    public PlayerId? LoserId => WinnerId is { } winner
        ? (winner == FirstPlayerId ? SecondPlayerId : FirstPlayerId)
        : null;

    public bool IsRated { get; }

    public int TotalTicks { get; }

    public static BattleSessionCompletedEvent CreateVictory(
        SessionId sessionId,
        SeasonId seasonId,
        PlayerId firstPlayerId,
        PlayerId secondPlayerId,
        PlayerId winnerId,
        bool isRated,
        int totalTicks,
        DateTimeOffset occurredAtUtc,
        Guid? eventId = null)
    {
        ValidateCommon(sessionId, seasonId, firstPlayerId, secondPlayerId, totalTicks, occurredAtUtc);

        if (winnerId.IsEmpty)
        {
            throw new ArgumentException("WinnerId cannot be empty for a victory outcome.", nameof(winnerId));
        }

        if (winnerId != firstPlayerId && winnerId != secondPlayerId)
        {
            throw new ArgumentException("WinnerId must match one of the participating players.", nameof(winnerId));
        }

        Guid resolvedEventId = ResolveEventId(eventId);

        return new BattleSessionCompletedEvent(
            resolvedEventId,
            occurredAtUtc.ToUniversalTime(),
            sessionId,
            seasonId,
            firstPlayerId,
            secondPlayerId,
            BattleOutcome.Victory,
            winnerId,
            isRated,
            totalTicks);
    }

    public static BattleSessionCompletedEvent CreateDraw(
        SessionId sessionId,
        SeasonId seasonId,
        PlayerId firstPlayerId,
        PlayerId secondPlayerId,
        bool isRated,
        int totalTicks,
        DateTimeOffset occurredAtUtc,
        Guid? eventId = null)
    {
        ValidateCommon(sessionId, seasonId, firstPlayerId, secondPlayerId, totalTicks, occurredAtUtc);

        Guid resolvedEventId = ResolveEventId(eventId);

        return new BattleSessionCompletedEvent(
            resolvedEventId,
            occurredAtUtc.ToUniversalTime(),
            sessionId,
            seasonId,
            firstPlayerId,
            secondPlayerId,
            BattleOutcome.Draw,
            winnerId: null,
            isRated,
            totalTicks);
    }

    internal static BattleSessionCompletedEvent Restore(
        Guid eventId,
        DateTimeOffset occurredAtUtc,
        SessionId sessionId,
        SeasonId seasonId,
        PlayerId firstPlayerId,
        PlayerId secondPlayerId,
        BattleOutcome outcome,
        PlayerId? winnerId,
        bool isRated,
        int totalTicks)
    {
        if (outcome == BattleOutcome.Victory)
        {
            if (winnerId is not { } resolvedWinner)
            {
                throw new ArgumentException("WinnerId is required for a victory outcome.", nameof(winnerId));
            }

            return CreateVictory(
                sessionId,
                seasonId,
                firstPlayerId,
                secondPlayerId,
                resolvedWinner,
                isRated,
                totalTicks,
                occurredAtUtc,
                eventId);
        }

        if (outcome == BattleOutcome.Draw)
        {
            if (winnerId is not null)
            {
                throw new ArgumentException("WinnerId must be null for a draw outcome.", nameof(winnerId));
            }

            return CreateDraw(
                sessionId,
                seasonId,
                firstPlayerId,
                secondPlayerId,
                isRated,
                totalTicks,
                occurredAtUtc,
                eventId);
        }

        throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "BattleOutcome must be Victory or Draw.");
    }

    private static void ValidateCommon(
        SessionId sessionId,
        SeasonId seasonId,
        PlayerId firstPlayerId,
        PlayerId secondPlayerId,
        int totalTicks,
        DateTimeOffset occurredAtUtc)
    {
        if (sessionId.IsEmpty)
        {
            throw new ArgumentException("SessionId cannot be empty.", nameof(sessionId));
        }

        if (seasonId.IsEmpty)
        {
            throw new ArgumentException("SeasonId cannot be empty.", nameof(seasonId));
        }

        if (firstPlayerId.IsEmpty)
        {
            throw new ArgumentException("FirstPlayerId cannot be empty.", nameof(firstPlayerId));
        }

        if (secondPlayerId.IsEmpty)
        {
            throw new ArgumentException("SecondPlayerId cannot be empty.", nameof(secondPlayerId));
        }

        if (firstPlayerId == secondPlayerId)
        {
            throw new ArgumentException("Participants must be two distinct players.", nameof(secondPlayerId));
        }

        if (totalTicks < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(totalTicks), totalTicks, "TotalTicks cannot be negative.");
        }

        if (occurredAtUtc == default)
        {
            throw new ArgumentException("OccurredAtUtc cannot be default.", nameof(occurredAtUtc));
        }
    }

    private static Guid ResolveEventId(Guid? eventId)
    {
        if (eventId is null)
        {
            return Guid.NewGuid();
        }

        if (eventId.Value == Guid.Empty)
        {
            throw new ArgumentException("EventId cannot be empty.", nameof(eventId));
        }

        return eventId.Value;
    }
}
