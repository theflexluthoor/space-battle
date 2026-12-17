using System.Text.Json.Serialization;

using SpaceBattle.BattleCore.Extensions;
using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.Rules.Bus;

/// <summary>
/// Domain event recorded when a rule modifier plugin is attached to a session's <see cref="RuleBus"/> (Flow 4.7).
/// </summary>
public sealed record RulePluginAttachedEvent : IDomainEvent
{
    [JsonConstructor]
    public RulePluginAttachedEvent(
        Guid eventId,
        DateTimeOffset occurredAtUtc,
        RuleId ruleId,
        int priority,
        bool hasActionInterceptor,
        bool hasTickPhaseHook)
    {
        if (eventId == Guid.Empty)
        {
            throw new ArgumentException("EventId cannot be empty.", nameof(eventId));
        }

        if (occurredAtUtc == default)
        {
            throw new ArgumentException("OccurredAtUtc cannot be default.", nameof(occurredAtUtc));
        }

        if (ruleId.IsEmpty)
        {
            throw new ArgumentException("RuleId cannot be empty.", nameof(ruleId));
        }

        EventId = eventId;
        OccurredAtUtc = occurredAtUtc.ToUniversalTime();
        RuleId = ruleId;
        Priority = priority;
        HasActionInterceptor = hasActionInterceptor;
        HasTickPhaseHook = hasTickPhaseHook;
    }

    public Guid EventId { get; }

    public DateTimeOffset OccurredAtUtc { get; }

    public RuleId RuleId { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int Priority { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public bool HasActionInterceptor { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public bool HasTickPhaseHook { get; }
}

/// <summary>
/// Domain event recorded when <see cref="RuleBus"/> finishes applying tick-phase rule hooks (Flow 4.7).
/// </summary>
public sealed record RuleInterceptorsAppliedEvent : IDomainEvent
{
    [JsonConstructor]
    public RuleInterceptorsAppliedEvent(
        Guid eventId,
        DateTimeOffset occurredAtUtc,
        SessionId sessionId,
        int tickNumber,
        TickPhase phase,
        int executedPluginCount)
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

        if (tickNumber < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tickNumber), tickNumber, "TickNumber cannot be negative.");
        }

        if (!Enum.IsDefined(phase))
        {
            throw new ArgumentOutOfRangeException(nameof(phase), phase, "TickPhase must be a defined value.");
        }

        if (executedPluginCount < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(executedPluginCount),
                executedPluginCount,
                "ExecutedPluginCount cannot be negative.");
        }

        EventId = eventId;
        OccurredAtUtc = occurredAtUtc.ToUniversalTime();
        SessionId = sessionId;
        TickNumber = tickNumber;
        Phase = phase;
        ExecutedPluginCount = executedPluginCount;
    }

    public Guid EventId { get; }

    public DateTimeOffset OccurredAtUtc { get; }

    public SessionId SessionId { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int TickNumber { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public TickPhase Phase { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int ExecutedPluginCount { get; }
}
