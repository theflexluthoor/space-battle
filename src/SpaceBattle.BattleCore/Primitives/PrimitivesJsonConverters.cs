using System.Text.Json;
using System.Text.Json.Serialization;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Primitives;

internal sealed class Vector2DJsonConverter : JsonConverter<Vector2D>
{
    public override Vector2D Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        Vector2DDto dto = JsonSerializer.Deserialize<Vector2DDto>(ref reader, options);
        DomainResult<Vector2D> result = Vector2D.Create(dto.X, dto.Y);

        return result.IsSuccess
            ? result.Value
            : throw new JsonException($"Invalid Vector2D JSON payload: {result.Error.Message}");
    }

    public override void Write(Utf8JsonWriter writer, Vector2D value, JsonSerializerOptions options)
    {
        JsonSerializer.Serialize(writer, new Vector2DDto(value.X, value.Y), options);
    }

    private readonly record struct Vector2DDto(
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] double X,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] double Y);
}

internal sealed class DiscreteAngleJsonConverter : JsonConverter<DiscreteAngle>
{
    public override DiscreteAngle Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        DiscreteAngleDto dto = JsonSerializer.Deserialize<DiscreteAngleDto>(ref reader, options);

        if (dto.DirectionsNumber < 2 || dto.Direction < 0 || dto.Direction >= dto.DirectionsNumber)
        {
            throw new JsonException("Invalid DiscreteAngle JSON payload.");
        }

        return DiscreteAngle.Create(dto.Direction, dto.DirectionsNumber).Value;
    }

    public override void Write(Utf8JsonWriter writer, DiscreteAngle value, JsonSerializerOptions options)
    {
        if (!value.IsInitialized)
        {
            throw new JsonException("Uninitialized DiscreteAngle cannot be serialized.");
        }

        JsonSerializer.Serialize(writer, new DiscreteAngleDto(value.Direction, value.DirectionsNumber), options);
    }

    private readonly record struct DiscreteAngleDto(
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] int Direction,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] int DirectionsNumber);
}

internal sealed class SectorBoundsJsonConverter : JsonConverter<SectorBounds>
{
    public override SectorBounds Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        SectorBoundsDto dto = JsonSerializer.Deserialize<SectorBoundsDto>(ref reader, options);
        DomainResult<SectorBounds> result = SectorBounds.Create(dto.MinX, dto.MaxX, dto.MinY, dto.MaxY);

        return result.IsSuccess
            ? result.Value
            : throw new JsonException($"Invalid SectorBounds JSON payload: {result.Error.Message}");
    }

    public override void Write(Utf8JsonWriter writer, SectorBounds value, JsonSerializerOptions options)
    {
        if (!value.IsInitialized)
        {
            throw new JsonException("Uninitialized SectorBounds cannot be serialized.");
        }

        JsonSerializer.Serialize(
            writer,
            new SectorBoundsDto(value.MinX, value.MaxX, value.MinY, value.MaxY),
            options);
    }

    private readonly record struct SectorBoundsDto(
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] double MinX,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] double MaxX,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] double MinY,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] double MaxY);
}

internal sealed class HitPointsJsonConverter : JsonConverter<HitPoints>
{
    public override HitPoints Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        HitPointsDto dto = JsonSerializer.Deserialize<HitPointsDto>(ref reader, options);
        DomainResult<HitPoints> result = HitPoints.Create(dto.Current, dto.Maximum);

        return result.IsSuccess
            ? result.Value
            : throw new JsonException($"Invalid HitPoints JSON payload: {result.Error.Message}");
    }

    public override void Write(Utf8JsonWriter writer, HitPoints value, JsonSerializerOptions options)
    {
        JsonSerializer.Serialize(writer, new HitPointsDto(value.Current, value.Maximum), options);
    }

    private readonly record struct HitPointsDto(
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] int Current,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] int Maximum);
}

internal sealed class DamageAbsorptionResultJsonConverter : JsonConverter<DamageAbsorptionResult>
{
    public override DamageAbsorptionResult Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        DamageAbsorptionResultDto dto = JsonSerializer.Deserialize<DamageAbsorptionResultDto>(ref reader, options);
        DomainResult<DamageAbsorptionResult> result =
            DamageAbsorptionResult.Create(dto.Remaining, dto.Absorbed, dto.Overflow);

        return result.IsSuccess
            ? result.Value
            : throw new JsonException($"Invalid DamageAbsorptionResult JSON payload: {result.Error.Message}");
    }

    public override void Write(
        Utf8JsonWriter writer,
        DamageAbsorptionResult value,
        JsonSerializerOptions options)
    {
        JsonSerializer.Serialize(
            writer,
            new DamageAbsorptionResultDto(value.Remaining, value.Absorbed, value.Overflow),
            options);
    }

    private readonly record struct DamageAbsorptionResultDto(
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] HitPoints Remaining,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] int Absorbed,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] int Overflow);
}
