using System.Text.Json;
using System.Text.Json.Serialization;

using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.Rules.Transactions;

/// <summary>
/// JSON converter enforcing invariant validation for <see cref="RuleStateKey"/> round-trip serialization.
/// </summary>
internal sealed class RuleStateKeyJsonConverter : JsonConverter<RuleStateKey>
{
    public override RuleStateKey Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        RuleStateKeyDto dto = JsonSerializer.Deserialize<RuleStateKeyDto>(ref reader, options);
        DomainResult<RuleStateKey> result = RuleStateKey.Create(dto.ShipId, dto.PropertyName ?? string.Empty);
        return result.IsSuccess
            ? result.Value
            : throw new JsonException($"Invalid RuleStateKey JSON payload: {result.Error.Message}");
    }

    public override void Write(
        Utf8JsonWriter writer,
        RuleStateKey value,
        JsonSerializerOptions options)
    {
        if (value.IsEmpty)
        {
            throw new JsonException("Empty RuleStateKey cannot be serialized.");
        }

        JsonSerializer.Serialize(
            writer,
            new RuleStateKeyDto(value.ShipId, value.PropertyName),
            options);
    }

    private readonly record struct RuleStateKeyDto(
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] ShipId ShipId,
        [property: JsonRequired] string? PropertyName);
}
