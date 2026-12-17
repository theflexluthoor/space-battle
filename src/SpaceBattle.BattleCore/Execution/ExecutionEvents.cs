using System.Text.Json.Serialization;

using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.BattleCore.Execution;

/// <summary>
/// Domain event recorded when an active battle session completes thread migration from one worker to another.
/// </summary>
public sealed record BattleSessionMigratedEvent : IDomainEvent
{
    [JsonConstructor]
    public BattleSessionMigratedEvent(
        Guid eventId,
        DateTimeOffset occurredAtUtc,
        SessionId sessionId,
        string fromWorkerId,
        string toWorkerId,
        int fromThreadId,
        int toThreadId,
        int atTick,
        long generation)
    {
        if (eventId == Guid.Empty)
        {
            throw new ArgumentException("EventId cannot be empty.", nameof(eventId));
        }

        if (occurredAtUtc == default)
        {
            throw new ArgumentException("OccurredAtUtc cannot be default.", nameof(occurredAtUtc));
        }

        if (sessionId.IsEmpty)
        {
            throw new ArgumentException("SessionId cannot be empty.", nameof(sessionId));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(fromWorkerId);
        ArgumentException.ThrowIfNullOrWhiteSpace(toWorkerId);

        if (fromThreadId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(fromThreadId), fromThreadId, "FromThreadId must be positive.");
        }

        if (toThreadId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(toThreadId), toThreadId, "ToThreadId must be positive.");
        }

        if (atTick < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(atTick), atTick, "AtTick cannot be negative.");
        }

        if (generation < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(generation), generation, "Generation must be at least 1.");
        }

        EventId = eventId;
        OccurredAtUtc = occurredAtUtc.ToUniversalTime();
        SessionId = sessionId;
        FromWorkerId = fromWorkerId.Trim();
        ToWorkerId = toWorkerId.Trim();
        FromThreadId = fromThreadId;
        ToThreadId = toThreadId;
        AtTick = atTick;
        Generation = generation;
    }

    public Guid EventId { get; }

    public DateTimeOffset OccurredAtUtc { get; }

    public SessionId SessionId { get; }

    public string FromWorkerId { get; }

    public string ToWorkerId { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int FromThreadId { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int ToThreadId { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int AtTick { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public long Generation { get; }
}
