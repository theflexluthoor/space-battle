using System.Text.Json;
using System.Text.Json.Serialization;

using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Policies;

/// <summary>
/// JSON converter enforcing invariant validation for <see cref="SensorProfile"/> round-trip serialization.
/// </summary>
internal sealed class SensorProfileJsonConverter : JsonConverter<SensorProfile>
{
    public override SensorProfile Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        SensorProfileDto dto = JsonSerializer.Deserialize<SensorProfileDto>(ref reader, options);
        DomainResult<SensorProfile> result = SensorProfile.Create(dto.VisionRadius, dto.RefreshIntervalTicks);
        return result.IsSuccess
            ? result.Value
            : throw new JsonException($"Invalid SensorProfile JSON payload: {result.Error.Message}");
    }

    public override void Write(
        Utf8JsonWriter writer,
        SensorProfile value,
        JsonSerializerOptions options)
    {
        if (!value.IsInitialized)
        {
            throw new JsonException("Uninitialized SensorProfile cannot be serialized.");
        }

        JsonSerializer.Serialize(
            writer,
            new SensorProfileDto(value.VisionRadius, value.RefreshIntervalTicks),
            options);
    }

    private readonly record struct SensorProfileDto(
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] double VisionRadius,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] int RefreshIntervalTicks);
}

/// <summary>
/// JSON converter enforcing legal state combinations for <see cref="BattleOutcomeEvaluation"/> round-trip serialization.
/// </summary>
internal sealed class BattleOutcomeEvaluationJsonConverter : JsonConverter<BattleOutcomeEvaluation>
{
    public override BattleOutcomeEvaluation Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        BattleOutcomeEvaluationDto dto = JsonSerializer.Deserialize<BattleOutcomeEvaluationDto>(ref reader, options);

        if (dto.Status == VictoryEvaluationStatus.InProgress)
        {
            return dto.WinnerFleetId is null && dto.WinnerPlayerId is null && dto.DrawReason is null
                ? BattleOutcomeEvaluation.InProgress()
                : throw new JsonException("InProgress BattleOutcomeEvaluation cannot contain winner or draw reason.");
        }

        if (dto.Status == VictoryEvaluationStatus.Victory)
        {
            return dto.WinnerFleetId is FleetId fleetId
                && dto.WinnerPlayerId is PlayerId playerId
                && dto.DrawReason is null
                ? BattleOutcomeEvaluation.Victory(fleetId, playerId)
                : throw new JsonException("Victory BattleOutcomeEvaluation requires winner identifiers and no draw reason.");
        }

        if (dto.Status == VictoryEvaluationStatus.Draw)
        {
            return dto.WinnerFleetId is null
                && dto.WinnerPlayerId is null
                && dto.DrawReason is VictoryDrawReason reason
                && Enum.IsDefined(reason)
                ? BattleOutcomeEvaluation.Draw(reason)
                : throw new JsonException("Draw BattleOutcomeEvaluation requires a defined draw reason and no winner.");
        }

        throw new JsonException($"Unsupported VictoryEvaluationStatus '{dto.Status}'.");
    }

    public override void Write(
        Utf8JsonWriter writer,
        BattleOutcomeEvaluation value,
        JsonSerializerOptions options)
    {
        JsonSerializer.Serialize(
            writer,
            new BattleOutcomeEvaluationDto(value.Status, value.WinnerFleetId, value.WinnerPlayerId, value.DrawReason),
            options);
    }

    private readonly record struct BattleOutcomeEvaluationDto(
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] VictoryEvaluationStatus Status,
        FleetId? WinnerFleetId,
        PlayerId? WinnerPlayerId,
        VictoryDrawReason? DrawReason);
}
