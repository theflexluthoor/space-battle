using System.Text.Json;
using System.Text.Json.Serialization;

using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Extensions;

/// <summary>
/// JSON converter enforcing invariant validation for <see cref="ActionInterceptionDecision"/> round-trip serialization.
/// </summary>
internal sealed class ActionInterceptionDecisionJsonConverter : JsonConverter<ActionInterceptionDecision>
{
    public override ActionInterceptionDecision Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        ActionInterceptionDecisionDto dto = JsonSerializer.Deserialize<ActionInterceptionDecisionDto>(ref reader, options);

        if (!dto.IsBlocked)
        {
            return dto.BlockedByRuleId is null && dto.Reason is null
                ? ActionInterceptionDecision.Allow()
                : throw new JsonException("Allowed ActionInterceptionDecision cannot contain BlockedByRuleId or Reason.");
        }

        return dto.Reason is not null
            ? ActionInterceptionDecision.Block(dto.Reason, dto.BlockedByRuleId)
            : throw new JsonException("Blocked ActionInterceptionDecision requires a non-null Reason.");
    }

    public override void Write(
        Utf8JsonWriter writer,
        ActionInterceptionDecision value,
        JsonSerializerOptions options)
    {
        JsonSerializer.Serialize(
            writer,
            new ActionInterceptionDecisionDto(value.IsBlocked, value.BlockedByRuleId, value.Reason),
            options);
    }

    private readonly record struct ActionInterceptionDecisionDto(
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] bool IsBlocked,
        RuleId? BlockedByRuleId,
        DomainError? Reason);
}
