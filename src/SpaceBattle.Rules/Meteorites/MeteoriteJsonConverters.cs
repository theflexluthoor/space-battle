using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

using SpaceBattle.Contracts.Results;

namespace SpaceBattle.Rules.Meteorites;

/// <summary>
/// JSON converter for <see cref="MeteoriteId"/> supporting string values and dictionary property keys.
/// </summary>
internal sealed class MeteoriteIdJsonConverter : JsonConverter<MeteoriteId>
{
    public override MeteoriteId Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
        {
            throw new JsonException("Expected a JSON string for MeteoriteId.");
        }

        return ParseOrThrow(reader.GetString());
    }

    public override void Write(
        Utf8JsonWriter writer,
        MeteoriteId value,
        JsonSerializerOptions options)
    {
        writer.WriteStringValue(EnsureNonEmpty(value));
    }

    public override MeteoriteId ReadAsPropertyName(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        return ParseOrThrow(reader.GetString());
    }

    public override void WriteAsPropertyName(
        Utf8JsonWriter writer,
        MeteoriteId value,
        JsonSerializerOptions options)
    {
        writer.WritePropertyName(EnsureNonEmpty(value).ToString("D", CultureInfo.InvariantCulture));
    }

    private static MeteoriteId ParseOrThrow(string? text)
    {
        if (!Guid.TryParse(text, CultureInfo.InvariantCulture, out Guid parsed) || parsed == Guid.Empty)
        {
            throw new JsonException("Invalid MeteoriteId JSON value.");
        }

        return MeteoriteId.From(parsed);
    }

    private static Guid EnsureNonEmpty(MeteoriteId value)
    {
        if (value.IsEmpty)
        {
            throw new JsonException("MeteoriteId cannot be serialized when empty.");
        }

        return value.Value;
    }
}

/// <summary>
/// JSON converter enforcing full validation on <see cref="MeteoriteSpawnConfig"/> round-trip serialization.
/// </summary>
internal sealed class MeteoriteSpawnConfigJsonConverter : JsonConverter<MeteoriteSpawnConfig>
{
    public override MeteoriteSpawnConfig Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        MeteoriteSpawnConfigDto dto = JsonSerializer.Deserialize<MeteoriteSpawnConfigDto>(ref reader, options);
        DomainResult<MeteoriteSpawnConfig> result = MeteoriteSpawnConfig.Create(
            dto.SpawnIntervalTicks,
            dto.MaxActiveMeteorites,
            dto.MinSpeed,
            dto.MaxSpeed,
            dto.MinRadius,
            dto.MaxRadius,
            dto.MinImpactForce,
            dto.MaxImpactForce);

        return result.IsSuccess
            ? result.Value
            : throw new JsonException($"Invalid MeteoriteSpawnConfig JSON payload: {result.Error.Message}");
    }

    public override void Write(
        Utf8JsonWriter writer,
        MeteoriteSpawnConfig value,
        JsonSerializerOptions options)
    {
        if (!value.IsInitialized)
        {
            throw new JsonException("Uninitialized MeteoriteSpawnConfig cannot be serialized.");
        }

        JsonSerializer.Serialize(
            writer,
            new MeteoriteSpawnConfigDto(
                value.SpawnIntervalTicks,
                value.MaxActiveMeteorites,
                value.MinSpeed,
                value.MaxSpeed,
                value.MinRadius,
                value.MaxRadius,
                value.MinImpactForce,
                value.MaxImpactForce),
            options);
    }

    private readonly record struct MeteoriteSpawnConfigDto(
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] int SpawnIntervalTicks,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] int MaxActiveMeteorites,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] double MinSpeed,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] double MaxSpeed,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] double MinRadius,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] double MaxRadius,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] double MinImpactForce,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] double MaxImpactForce);
}

/// <summary>
/// JSON converter enforcing canonical ordering and uniqueness on <see cref="CosmicHazardsRadar"/> round-trip serialization.
/// </summary>
internal sealed class CosmicHazardsRadarJsonConverter : JsonConverter<CosmicHazardsRadar>
{
    public override CosmicHazardsRadar Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        CosmicHazardsRadarDto dto = JsonSerializer.Deserialize<CosmicHazardsRadarDto>(ref reader, options);
        DomainResult<CosmicHazardsRadar> result = CosmicHazardsRadar.Restore(dto.TickNumber, dto.ActiveMeteorites);

        return result.IsSuccess
            ? result.Value
            : throw new JsonException($"Invalid CosmicHazardsRadar JSON payload: {result.Error.Message}");
    }

    public override void Write(
        Utf8JsonWriter writer,
        CosmicHazardsRadar value,
        JsonSerializerOptions options)
    {
        JsonSerializer.Serialize(
            writer,
            new CosmicHazardsRadarDto(value.TickNumber, value.ActiveMeteorites),
            options);
    }

    private readonly record struct CosmicHazardsRadarDto(
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] int TickNumber,
        [property: JsonRequired] IReadOnlyList<MeteoriteTelemetry>? ActiveMeteorites);
}
