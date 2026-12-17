using System.Text.Json;
using System.Text.Json.Serialization;

using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Physics;

/// <summary>
/// JSON converter enforcing invariant validation for <see cref="SweptCircle"/> round-trip serialization.
/// </summary>
internal sealed class SweptCircleJsonConverter : JsonConverter<SweptCircle>
{
    public override SweptCircle Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        SweptCircleDto dto = JsonSerializer.Deserialize<SweptCircleDto>(ref reader, options);
        DomainResult<SweptCircle> result = SweptCircle.Create(dto.StartPosition, dto.EndPosition, dto.Radius);
        return result.IsSuccess
            ? result.Value
            : throw new JsonException($"Invalid SweptCircle JSON payload: {result.Error.Message}");
    }

    public override void Write(
        Utf8JsonWriter writer,
        SweptCircle value,
        JsonSerializerOptions options)
    {
        JsonSerializer.Serialize(
            writer,
            new SweptCircleDto(value.StartPosition, value.EndPosition, value.Radius),
            options);
    }

    private readonly record struct SweptCircleDto(
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] Vector2D StartPosition,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] Vector2D EndPosition,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] double Radius);
}

/// <summary>
/// JSON converter enforcing invariant validation for <see cref="CollisionResult"/> round-trip serialization.
/// </summary>
internal sealed class CollisionResultJsonConverter : JsonConverter<CollisionResult>
{
    public override CollisionResult Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        CollisionResultDto dto = JsonSerializer.Deserialize<CollisionResultDto>(ref reader, options);
        if (!dto.HasCollided)
        {
            return dto.TimeOfImpact == 0.0 && dto.ContactPoint == Vector2D.Zero
                ? CollisionResult.None
                : throw new JsonException("Non-colliding CollisionResult must have zero TimeOfImpact and ContactPoint.");
        }

        if (!double.IsFinite(dto.TimeOfImpact) || dto.TimeOfImpact < 0.0 || dto.TimeOfImpact > 1.0)
        {
            throw new JsonException("Colliding CollisionResult TimeOfImpact must lie within [0, 1].");
        }

        return CollisionResult.Hit(dto.TimeOfImpact, dto.ContactPoint);
    }

    public override void Write(
        Utf8JsonWriter writer,
        CollisionResult value,
        JsonSerializerOptions options)
    {
        JsonSerializer.Serialize(
            writer,
            new CollisionResultDto(value.HasCollided, value.TimeOfImpact, value.ContactPoint),
            options);
    }

    private readonly record struct CollisionResultDto(
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] bool HasCollided,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] double TimeOfImpact,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] Vector2D ContactPoint);
}
