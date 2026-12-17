using System.Text.Json;
using System.Text.Json.Serialization;

using SpaceBattle.Contracts.Results;

namespace SpaceBattle.Rules.Resources;

/// <summary>
/// JSON converter enforcing invariant validation for <see cref="FuelConsumptionConfig"/> round-trip serialization.
/// </summary>
internal sealed class FuelConsumptionConfigJsonConverter : JsonConverter<FuelConsumptionConfig>
{
    public override FuelConsumptionConfig Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        FuelConsumptionConfigDto dto = JsonSerializer.Deserialize<FuelConsumptionConfigDto>(ref reader, options);
        DomainResult<FuelConsumptionConfig> result = FuelConsumptionConfig.Create(dto.MoveCost, dto.RotateCostPerStep);
        return result.IsSuccess
            ? result.Value
            : throw new JsonException($"Invalid FuelConsumptionConfig JSON payload: {result.Error.Message}");
    }

    public override void Write(
        Utf8JsonWriter writer,
        FuelConsumptionConfig value,
        JsonSerializerOptions options)
    {
        if (!value.IsInitialized)
        {
            throw new JsonException("Uninitialized FuelConsumptionConfig cannot be serialized.");
        }

        JsonSerializer.Serialize(
            writer,
            new FuelConsumptionConfigDto(value.MoveCost, value.RotateCostPerStep),
            options);
    }

    private readonly record struct FuelConsumptionConfigDto(
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] int MoveCost,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] int RotateCostPerStep);
}

/// <summary>
/// JSON converter enforcing canonical ordering and uniqueness for <see cref="ShipResourcesSummary"/> round-trip serialization.
/// </summary>
internal sealed class ShipResourcesSummaryJsonConverter : JsonConverter<ShipResourcesSummary>
{
    public override ShipResourcesSummary Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        ShipResourcesSummaryDto dto = JsonSerializer.Deserialize<ShipResourcesSummaryDto>(ref reader, options);
        DomainResult<ShipResourcesSummary> result = ShipResourcesSummary.Restore(dto.Ships);
        return result.IsSuccess
            ? result.Value
            : throw new JsonException($"Invalid ShipResourcesSummary JSON payload: {result.Error.Message}");
    }

    public override void Write(
        Utf8JsonWriter writer,
        ShipResourcesSummary value,
        JsonSerializerOptions options)
    {
        JsonSerializer.Serialize(
            writer,
            new ShipResourcesSummaryDto(value.Ships),
            options);
    }

    private readonly record struct ShipResourcesSummaryDto(
        [property: JsonRequired] IReadOnlyList<ShipResourceEntry>? Ships);
}
