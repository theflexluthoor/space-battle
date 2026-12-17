using System.Text.Json;
using System.Text.Json.Serialization;

using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.Tournament.Leaderboard;

/// <summary>
/// JSON converter enforcing canonical ordering and invariant validation on <see cref="LeaderboardSnapshot"/>.
/// </summary>
internal sealed class LeaderboardSnapshotJsonConverter : JsonConverter<LeaderboardSnapshot>
{
    public override LeaderboardSnapshot Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        LeaderboardSnapshotDto dto = JsonSerializer.Deserialize<LeaderboardSnapshotDto>(ref reader, options);
        DomainResult<LeaderboardSnapshot> result = LeaderboardSnapshot.Restore(
            dto.SeasonId,
            dto.Status,
            dto.Version,
            dto.TotalPlayers,
            dto.CapturedAtUtc,
            dto.Entries);

        return result.IsSuccess
            ? result.Value
            : throw new JsonException($"Invalid LeaderboardSnapshot JSON payload: {result.Error.Message}");
    }

    public override void Write(
        Utf8JsonWriter writer,
        LeaderboardSnapshot value,
        JsonSerializerOptions options)
    {
        JsonSerializer.Serialize(
            writer,
            new LeaderboardSnapshotDto(
                value.SeasonId,
                value.Status,
                value.Version,
                value.TotalPlayers,
                value.CapturedAtUtc,
                value.Entries),
            options);
    }

    private readonly record struct LeaderboardSnapshotDto(
        [property: JsonRequired] SeasonId SeasonId,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] SeasonStatus Status,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] long Version,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] int TotalPlayers,
        [property: JsonRequired] DateTimeOffset CapturedAtUtc,
        [property: JsonRequired] IReadOnlyList<LeaderboardEntry>? Entries);
}

/// <summary>
/// JSON converter enforcing full snapshot validation on <see cref="SeasonFinalStandings"/>.
/// </summary>
internal sealed class SeasonFinalStandingsJsonConverter : JsonConverter<SeasonFinalStandings>
{
    public override SeasonFinalStandings Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        SeasonFinalStandingsDto dto = JsonSerializer.Deserialize<SeasonFinalStandingsDto>(ref reader, options);
        DomainResult<SeasonFinalStandings> result = SeasonFinalStandings.Restore(
            dto.SeasonId,
            dto.FinalVersion,
            dto.ClosedAtUtc,
            dto.Standings);

        return result.IsSuccess
            ? result.Value
            : throw new JsonException($"Invalid SeasonFinalStandings JSON payload: {result.Error.Message}");
    }

    public override void Write(
        Utf8JsonWriter writer,
        SeasonFinalStandings value,
        JsonSerializerOptions options)
    {
        JsonSerializer.Serialize(
            writer,
            new SeasonFinalStandingsDto(
                value.SeasonId,
                value.FinalVersion,
                value.ClosedAtUtc,
                value.Standings),
            options);
    }

    private readonly record struct SeasonFinalStandingsDto(
        [property: JsonRequired] SeasonId SeasonId,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] long FinalVersion,
        [property: JsonRequired] DateTimeOffset ClosedAtUtc,
        [property: JsonRequired] IReadOnlyList<LeaderboardEntry>? Standings);
}
