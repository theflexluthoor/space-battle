using System.Text.Json;
using System.Text.Json.Serialization;

using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.Tournament.Profiles;

/// <summary>
/// JSON converter enforcing lower-bound validation (<c>Value &gt;= 100</c>) on <see cref="Rating"/>.
/// </summary>
internal sealed class RatingJsonConverter : JsonConverter<Rating>
{
    public override Rating Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.Number || !reader.TryGetInt32(out int rawValue))
        {
            throw new JsonException("Expected a 32-bit integer JSON number for Rating.");
        }

        DomainResult<Rating> result = Rating.Create(rawValue);
        return result.IsSuccess
            ? result.Value
            : throw new JsonException($"Invalid Rating JSON value: {result.Error.Message}");
    }

    public override void Write(
        Utf8JsonWriter writer,
        Rating value,
        JsonSerializerOptions options)
    {
        if (!value.IsInitialized)
        {
            throw new JsonException("Uninitialized Rating cannot be serialized.");
        }

        writer.WriteNumberValue(value.Value);
    }
}

/// <summary>
/// JSON converter enforcing full aggregate invariants on <see cref="PlayerProfile"/> round-trip serialization.
/// </summary>
internal sealed class PlayerProfileJsonConverter : JsonConverter<PlayerProfile>
{
    public override PlayerProfile Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        PlayerProfileDto dto = JsonSerializer.Deserialize<PlayerProfileDto>(ref reader, options);
        DomainResult<PlayerProfile> result = PlayerProfile.Restore(
            dto.PlayerId,
            dto.CurrentRating,
            dto.FrozenRating,
            dto.Status,
            dto.CreatedAtUtc,
            dto.DeactivationRequestedAtUtc,
            dto.DeactivatedAtUtc,
            dto.MatchHistory);

        return result.IsSuccess
            ? result.Value
            : throw new JsonException($"Invalid PlayerProfile JSON payload: {result.Error.Message}");
    }

    public override void Write(
        Utf8JsonWriter writer,
        PlayerProfile value,
        JsonSerializerOptions options)
    {
        JsonSerializer.Serialize(
            writer,
            new PlayerProfileDto(
                value.PlayerId,
                value.CurrentRating,
                value.FrozenRating,
                value.Status,
                value.CreatedAtUtc,
                value.DeactivationRequestedAtUtc,
                value.DeactivatedAtUtc,
                value.MatchHistory),
            options);
    }

    private readonly record struct PlayerProfileDto(
        [property: JsonRequired] PlayerId PlayerId,
        [property: JsonRequired] Rating CurrentRating,
        Rating? FrozenRating,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] PlayerProfileStatus Status,
        [property: JsonRequired] DateTimeOffset CreatedAtUtc,
        DateTimeOffset? DeactivationRequestedAtUtc,
        DateTimeOffset? DeactivatedAtUtc,
        [property: JsonRequired] IReadOnlyList<PlayerRatedMatchEntry>? MatchHistory);
}

/// <summary>
/// JSON converter enforcing read-model invariants on <see cref="PlayerRatedMatchHistory"/> round-trip serialization.
/// </summary>
internal sealed class PlayerRatedMatchHistoryJsonConverter : JsonConverter<PlayerRatedMatchHistory>
{
    public override PlayerRatedMatchHistory Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        PlayerRatedMatchHistoryDto dto = JsonSerializer.Deserialize<PlayerRatedMatchHistoryDto>(ref reader, options);
        DomainResult<PlayerRatedMatchHistory> result = PlayerRatedMatchHistory.Restore(
            dto.PlayerId,
            dto.CurrentRating,
            dto.Status,
            dto.FrozenRating,
            dto.Entries);

        return result.IsSuccess
            ? result.Value
            : throw new JsonException($"Invalid PlayerRatedMatchHistory JSON payload: {result.Error.Message}");
    }

    public override void Write(
        Utf8JsonWriter writer,
        PlayerRatedMatchHistory value,
        JsonSerializerOptions options)
    {
        JsonSerializer.Serialize(
            writer,
            new PlayerRatedMatchHistoryDto(
                value.PlayerId,
                value.CurrentRating,
                value.Status,
                value.FrozenRating,
                value.Entries),
            options);
    }

    private readonly record struct PlayerRatedMatchHistoryDto(
        [property: JsonRequired] PlayerId PlayerId,
        [property: JsonRequired] Rating CurrentRating,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] PlayerProfileStatus Status,
        Rating? FrozenRating,
        [property: JsonRequired] IReadOnlyList<PlayerRatedMatchEntry>? Entries);
}
