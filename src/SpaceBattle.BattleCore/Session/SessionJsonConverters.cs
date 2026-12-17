using System.Text.Json;
using System.Text.Json.Serialization;

using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Session;

/// <summary>
/// JSON converter enforcing invariant validation for <see cref="BattleSessionConfig"/> round-trip serialization.
/// </summary>
internal sealed class BattleSessionConfigJsonConverter : JsonConverter<BattleSessionConfig>
{
    public override BattleSessionConfig Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        BattleSessionConfigDto dto = JsonSerializer.Deserialize<BattleSessionConfigDto>(ref reader, options);
        DomainResult<BattleSessionConfig> result = BattleSessionConfig.Create(
            dto.SessionId,
            dto.SeasonId,
            dto.SectorBounds,
            dto.MaxTicks,
            dto.Seed,
            dto.IsRated);

        return result.IsSuccess
            ? result.Value
            : throw new JsonException($"Invalid BattleSessionConfig JSON payload: {result.Error.Message}");
    }

    public override void Write(
        Utf8JsonWriter writer,
        BattleSessionConfig value,
        JsonSerializerOptions options)
    {
        JsonSerializer.Serialize(
            writer,
            new BattleSessionConfigDto(
                value.SessionId,
                value.SeasonId,
                value.SectorBounds,
                value.MaxTicks,
                value.Seed,
                value.IsRated),
            options);
    }

    private readonly record struct BattleSessionConfigDto(
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] SessionId SessionId,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] SeasonId SeasonId,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] SectorBounds SectorBounds,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] int MaxTicks,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] int Seed,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] bool IsRated);
}
