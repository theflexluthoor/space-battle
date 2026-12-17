using System.Text.Json;
using System.Text.Json.Serialization;

using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Damage;

/// <summary>
/// JSON converter enforcing invariant validation for <see cref="DamageModelConfig"/> round-trip serialization.
/// </summary>
internal sealed class DamageModelConfigJsonConverter : JsonConverter<DamageModelConfig>
{
    public override DamageModelConfig Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        DamageModelConfigDto dto = JsonSerializer.Deserialize<DamageModelConfigDto>(ref reader, options);
        DomainResult<DamageModelConfig> result = DamageModelConfig.Create(
            dto.ShieldMultiplier,
            dto.HullMultiplier,
            dto.ShieldPenetrationRatio);

        return result.IsSuccess
            ? result.Value
            : throw new JsonException($"Invalid DamageModelConfig JSON payload: {result.Error.Message}");
    }

    public override void Write(
        Utf8JsonWriter writer,
        DamageModelConfig value,
        JsonSerializerOptions options)
    {
        if (!value.IsInitialized)
        {
            throw new JsonException("Uninitialized DamageModelConfig cannot be serialized.");
        }

        JsonSerializer.Serialize(
            writer,
            new DamageModelConfigDto(value.ShieldMultiplier, value.HullMultiplier, value.ShieldPenetrationRatio),
            options);
    }

    private readonly record struct DamageModelConfigDto(
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] double ShieldMultiplier,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] double HullMultiplier,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] double ShieldPenetrationRatio);
}
