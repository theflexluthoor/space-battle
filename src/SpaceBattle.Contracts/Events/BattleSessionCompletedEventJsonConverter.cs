using System.Text.Json;
using System.Text.Json.Serialization;
using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.Contracts.Events;

/// <summary>
/// Preserves <see cref="BattleSessionCompletedEvent"/> domain invariants across JSON serialization and deserialization
/// while keeping its constructor encapsulated behind static factories.
/// </summary>
internal sealed class BattleSessionCompletedEventJsonConverter : JsonConverter<BattleSessionCompletedEvent>
{
    public override BattleSessionCompletedEvent Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        BattleSessionCompletedEventDto dto =
            JsonSerializer.Deserialize<BattleSessionCompletedEventDto>(ref reader, options);

        try
        {
            return BattleSessionCompletedEvent.Restore(
                dto.EventId,
                dto.OccurredAtUtc,
                dto.SessionId,
                dto.SeasonId,
                dto.FirstPlayerId,
                dto.SecondPlayerId,
                dto.Outcome,
                dto.WinnerId,
                dto.IsRated,
                dto.TotalTicks);
        }
        catch (ArgumentException ex)
        {
            throw new JsonException($"Invalid BattleSessionCompletedEvent JSON payload: {ex.Message}", ex);
        }
    }

    public override void Write(
        Utf8JsonWriter writer,
        BattleSessionCompletedEvent value,
        JsonSerializerOptions options)
    {
        BattleSessionCompletedEventDto dto = new(
            value.EventId,
            value.OccurredAtUtc,
            value.SessionId,
            value.SeasonId,
            value.FirstPlayerId,
            value.SecondPlayerId,
            value.Outcome,
            value.WinnerId,
            value.IsRated,
            value.TotalTicks);

        JsonSerializer.Serialize(writer, dto, options);
    }

    private readonly record struct BattleSessionCompletedEventDto(
        Guid EventId,
        DateTimeOffset OccurredAtUtc,
        SessionId SessionId,
        SeasonId SeasonId,
        PlayerId FirstPlayerId,
        PlayerId SecondPlayerId,
        BattleOutcome Outcome,
        PlayerId? WinnerId,
        bool IsRated,
        int TotalTicks);
}
