using System.Text.Json;
using System.Text.Json.Serialization;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Catalogs;

internal abstract class CatalogStringIdJsonConverter<TId> : JsonConverter<TId>
    where TId : struct
{
    protected abstract TId CreateFromString(string value);

    protected abstract string GetValue(TId value);

    public sealed override TId Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
        {
            throw new JsonException($"Expected a JSON string for {typeof(TId).Name}.");
        }

        return ParseOrThrow(reader.GetString());
    }

    public sealed override void Write(
        Utf8JsonWriter writer,
        TId value,
        JsonSerializerOptions options)
    {
        writer.WriteStringValue(EnsureNonEmpty(value));
    }

    public sealed override TId ReadAsPropertyName(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        return ParseOrThrow(reader.GetString());
    }

    public sealed override void WriteAsPropertyName(
        Utf8JsonWriter writer,
        TId value,
        JsonSerializerOptions options)
    {
        writer.WritePropertyName(EnsureNonEmpty(value));
    }

    private TId ParseOrThrow(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new JsonException($"{typeof(TId).Name} cannot be null or whitespace.");
        }

        return CreateFromString(text);
    }

    private string EnsureNonEmpty(TId value)
    {
        string raw = GetValue(value);
        if (string.IsNullOrWhiteSpace(raw))
        {
            throw new JsonException($"{typeof(TId).Name} cannot be serialized when empty.");
        }

        return raw;
    }
}

internal sealed class ShipClassIdJsonConverter : CatalogStringIdJsonConverter<ShipClassId>
{
    protected override ShipClassId CreateFromString(string value) => ShipClassId.Create(value);

    protected override string GetValue(ShipClassId value) => value.Value;
}

internal sealed class WeaponTypeIdJsonConverter : CatalogStringIdJsonConverter<WeaponTypeId>
{
    protected override WeaponTypeId CreateFromString(string value) => WeaponTypeId.Create(value);

    protected override string GetValue(WeaponTypeId value) => value.Value;
}

internal sealed class ShipClassJsonConverter : JsonConverter<ShipClass>
{
    public override ShipClass Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        ShipClassDto dto = JsonSerializer.Deserialize<ShipClassDto>(ref reader, options);
        DomainResult<ShipClass> result = ShipClass.Restore(
            dto.Id,
            dto.Name,
            dto.MaxHull,
            dto.MaxShield,
            dto.Speed,
            dto.HitboxRadius,
            dto.BaseFuelCapacity,
            dto.BaseAmmoCapacity,
            dto.Status);

        return result.IsSuccess
            ? result.Value
            : throw new JsonException($"Invalid ShipClass JSON payload: {result.Error.Message}");
    }

    public override void Write(
        Utf8JsonWriter writer,
        ShipClass value,
        JsonSerializerOptions options)
    {
        ShipClassDto dto = new(
            value.Id,
            value.Name,
            value.MaxHull,
            value.MaxShield,
            value.Speed,
            value.HitboxRadius,
            value.BaseFuelCapacity,
            value.BaseAmmoCapacity,
            value.Status);

        JsonSerializer.Serialize(writer, dto, options);
    }

    private readonly record struct ShipClassDto(
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] ShipClassId Id,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] string Name,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] int MaxHull,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] int MaxShield,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] double Speed,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] double HitboxRadius,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] int BaseFuelCapacity,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] int BaseAmmoCapacity,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] PublicationStatus Status);
}

internal sealed class WeaponTypeJsonConverter : JsonConverter<WeaponType>
{
    public override WeaponType Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        WeaponTypeDto dto = JsonSerializer.Deserialize<WeaponTypeDto>(ref reader, options);
        DomainResult<WeaponType> result = WeaponType.Restore(
            dto.Id,
            dto.Name,
            dto.Damage,
            dto.MissileSpeed,
            dto.BlastRadius,
            dto.CooldownTicks,
            dto.Status);

        return result.IsSuccess
            ? result.Value
            : throw new JsonException($"Invalid WeaponType JSON payload: {result.Error.Message}");
    }

    public override void Write(
        Utf8JsonWriter writer,
        WeaponType value,
        JsonSerializerOptions options)
    {
        WeaponTypeDto dto = new(
            value.Id,
            value.Name,
            value.Damage,
            value.MissileSpeed,
            value.BlastRadius,
            value.CooldownTicks,
            value.Status);

        JsonSerializer.Serialize(writer, dto, options);
    }

    private readonly record struct WeaponTypeDto(
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] WeaponTypeId Id,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] string Name,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] int Damage,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] double MissileSpeed,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] double BlastRadius,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] int CooldownTicks,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] PublicationStatus Status);
}
