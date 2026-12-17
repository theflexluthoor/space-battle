using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

using SpaceBattle.Contracts.Results;

namespace SpaceBattle.Rules.Refueling;

/// <summary>
/// JSON converter for <see cref="RefuelerId"/> supporting string values and dictionary property keys.
/// </summary>
internal sealed class RefuelerIdJsonConverter : JsonConverter<RefuelerId>
{
    public override RefuelerId Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
        {
            throw new JsonException("Expected a JSON string for RefuelerId.");
        }

        return ParseOrThrow(reader.GetString());
    }

    public override void Write(
        Utf8JsonWriter writer,
        RefuelerId value,
        JsonSerializerOptions options)
    {
        writer.WriteStringValue(EnsureNonEmpty(value));
    }

    public override RefuelerId ReadAsPropertyName(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        return ParseOrThrow(reader.GetString());
    }

    public override void WriteAsPropertyName(
        Utf8JsonWriter writer,
        RefuelerId value,
        JsonSerializerOptions options)
    {
        writer.WritePropertyName(EnsureNonEmpty(value).ToString("D", CultureInfo.InvariantCulture));
    }

    private static RefuelerId ParseOrThrow(string? text)
    {
        if (!Guid.TryParse(text, CultureInfo.InvariantCulture, out Guid parsed) || parsed == Guid.Empty)
        {
            throw new JsonException("Invalid RefuelerId JSON value.");
        }

        return RefuelerId.From(parsed);
    }

    private static Guid EnsureNonEmpty(RefuelerId value)
    {
        if (value.IsEmpty)
        {
            throw new JsonException("RefuelerId cannot be serialized when empty.");
        }

        return value.Value;
    }
}

/// <summary>
/// JSON converter enforcing full validation on <see cref="RefuelerConfig"/> round-trip serialization.
/// </summary>
internal sealed class RefuelerConfigJsonConverter : JsonConverter<RefuelerConfig>
{
    public override RefuelerConfig Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        RefuelerConfigDto dto = JsonSerializer.Deserialize<RefuelerConfigDto>(ref reader, options);
        DomainResult<RefuelerConfig> result = RefuelerConfig.Create(
            dto.FuelCapacity,
            dto.DockingRadius,
            dto.Speed,
            dto.TransferPortion,
            dto.LowFuelThresholdRatio,
            dto.MaxApproachTicks,
            dto.CooldownTicks);

        return result.IsSuccess
            ? result.Value
            : throw new JsonException($"Invalid RefuelerConfig JSON payload: {result.Error.Message}");
    }

    public override void Write(
        Utf8JsonWriter writer,
        RefuelerConfig value,
        JsonSerializerOptions options)
    {
        if (!value.IsInitialized)
        {
            throw new JsonException("Uninitialized RefuelerConfig cannot be serialized.");
        }

        JsonSerializer.Serialize(
            writer,
            new RefuelerConfigDto(
                value.FuelCapacity,
                value.DockingRadius,
                value.Speed,
                value.TransferPortion,
                value.LowFuelThresholdRatio,
                value.MaxApproachTicks,
                value.CooldownTicks),
            options);
    }

    private readonly record struct RefuelerConfigDto(
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] int FuelCapacity,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] double DockingRadius,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] double Speed,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] int TransferPortion,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] double LowFuelThresholdRatio,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] int MaxApproachTicks,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] int CooldownTicks);
}

/// <summary>
/// JSON converter enforcing canonical ordering and uniqueness on <see cref="RefuelingServiceMonitor"/> round-trip serialization.
/// </summary>
internal sealed class RefuelingServiceMonitorJsonConverter : JsonConverter<RefuelingServiceMonitor>
{
    public override RefuelingServiceMonitor Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        RefuelingServiceMonitorDto dto = JsonSerializer.Deserialize<RefuelingServiceMonitorDto>(ref reader, options);
        DomainResult<RefuelingServiceMonitor> result = RefuelingServiceMonitor.Restore(dto.TickNumber, dto.Refuelers);

        return result.IsSuccess
            ? result.Value
            : throw new JsonException($"Invalid RefuelingServiceMonitor JSON payload: {result.Error.Message}");
    }

    public override void Write(
        Utf8JsonWriter writer,
        RefuelingServiceMonitor value,
        JsonSerializerOptions options)
    {
        JsonSerializer.Serialize(
            writer,
            new RefuelingServiceMonitorDto(value.TickNumber, value.Refuelers),
            options);
    }

    private readonly record struct RefuelingServiceMonitorDto(
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] int TickNumber,
        [property: JsonRequired] IReadOnlyList<RefuelerTelemetry>? Refuelers);
}
