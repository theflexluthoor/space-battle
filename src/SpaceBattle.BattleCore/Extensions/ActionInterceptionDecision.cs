using System.Text.Json.Serialization;

using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Extensions;

/// <summary>
/// Immutable decision returned by <see cref="IBattleActionInterceptor.BeforeAction"/>
/// indicating whether a ship command may proceed or is blocked by a rule (Flow 4.1-4.3, 4.7).
/// </summary>
[JsonConverter(typeof(ActionInterceptionDecisionJsonConverter))]
public readonly record struct ActionInterceptionDecision
{
    public static readonly ActionInterceptionDecision Allowed = new(
        isBlocked: false,
        blockedByRuleId: null,
        reason: null);

    private ActionInterceptionDecision(bool isBlocked, RuleId? blockedByRuleId, DomainError? reason)
    {
        IsBlocked = isBlocked;
        BlockedByRuleId = blockedByRuleId;
        Reason = reason;
    }

    public bool IsBlocked { get; }

    [JsonIgnore]
    public bool IsAllowed => !IsBlocked;

    public RuleId? BlockedByRuleId { get; }

    public DomainError? Reason { get; }

    public static ActionInterceptionDecision Allow()
    {
        return Allowed;
    }

    public static ActionInterceptionDecision Block(DomainError reason, RuleId? blockedByRuleId = null)
    {
        ArgumentNullException.ThrowIfNull(reason);

        if (blockedByRuleId is { IsEmpty: true })
        {
            throw new ArgumentException("BlockedByRuleId cannot be empty when specified.", nameof(blockedByRuleId));
        }

        return new ActionInterceptionDecision(isBlocked: true, blockedByRuleId, reason);
    }
}
