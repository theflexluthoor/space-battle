using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SpaceBattle.Contracts.Identifiers;

/// <summary>
/// Template Method base converter for GUID-backed strongly typed identifiers.
/// </summary>
internal abstract class GuidStronglyTypedIdJsonConverter<TId> : JsonConverter<TId>
    where TId : struct
{
    protected abstract TId FromGuid(Guid value);

    protected abstract Guid GetValue(TId value);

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
        writer.WritePropertyName(EnsureNonEmpty(value).ToString("D", CultureInfo.InvariantCulture));
    }

    private TId ParseOrThrow(string? text)
    {
        if (!Guid.TryParse(text, CultureInfo.InvariantCulture, out Guid parsed) || parsed == Guid.Empty)
        {
            throw new JsonException($"Invalid {typeof(TId).Name} JSON value.");
        }

        return FromGuid(parsed);
    }

    private Guid EnsureNonEmpty(TId value)
    {
        Guid raw = GetValue(value);
        if (raw == Guid.Empty)
        {
            throw new JsonException($"{typeof(TId).Name} cannot be serialized when empty.");
        }

        return raw;
    }
}

/// <summary>
/// Template Method base converter for string-backed strongly typed identifiers.
/// </summary>
internal abstract class StringStronglyTypedIdJsonConverter<TId> : JsonConverter<TId>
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

internal sealed class SessionIdJsonConverter : GuidStronglyTypedIdJsonConverter<SessionId>
{
    protected override SessionId FromGuid(Guid value) => SessionId.From(value);

    protected override Guid GetValue(SessionId value) => value.Value;
}

internal sealed class PlayerIdJsonConverter : GuidStronglyTypedIdJsonConverter<PlayerId>
{
    protected override PlayerId FromGuid(Guid value) => PlayerId.From(value);

    protected override Guid GetValue(PlayerId value) => value.Value;
}

internal sealed class FleetIdJsonConverter : GuidStronglyTypedIdJsonConverter<FleetId>
{
    protected override FleetId FromGuid(Guid value) => FleetId.From(value);

    protected override Guid GetValue(FleetId value) => value.Value;
}

internal sealed class ShipIdJsonConverter : GuidStronglyTypedIdJsonConverter<ShipId>
{
    protected override ShipId FromGuid(Guid value) => ShipId.From(value);

    protected override Guid GetValue(ShipId value) => value.Value;
}

internal sealed class MissileIdJsonConverter : GuidStronglyTypedIdJsonConverter<MissileId>
{
    protected override MissileId FromGuid(Guid value) => MissileId.From(value);

    protected override Guid GetValue(MissileId value) => value.Value;
}

internal sealed class SeasonIdJsonConverter : StringStronglyTypedIdJsonConverter<SeasonId>
{
    protected override SeasonId CreateFromString(string value) => SeasonId.Create(value);

    protected override string GetValue(SeasonId value) => value.Value;
}

internal sealed class RuleIdJsonConverter : StringStronglyTypedIdJsonConverter<RuleId>
{
    protected override RuleId CreateFromString(string value) => RuleId.Create(value);

    protected override string GetValue(RuleId value) => value.Value;
}
