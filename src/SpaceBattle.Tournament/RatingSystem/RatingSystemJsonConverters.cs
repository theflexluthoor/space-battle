using System.Text.Json;
using System.Text.Json.Serialization;

using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;
using SpaceBattle.Tournament.Profiles;

namespace SpaceBattle.Tournament.RatingSystem;

/// <summary>
/// JSON converter enforcing full validation on <see cref="EloRatingConfig"/> round-trip serialization.
/// </summary>
internal sealed class EloRatingConfigJsonConverter : JsonConverter<EloRatingConfig>
{
    public override EloRatingConfig Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        EloRatingConfigDto dto = JsonSerializer.Deserialize<EloRatingConfigDto>(ref reader, options);
        DomainResult<EloRatingConfig> result = EloRatingConfig.Create(dto.KFactor, dto.ScaleFactor);

        return result.IsSuccess
            ? result.Value
            : throw new JsonException($"Invalid EloRatingConfig JSON payload: {result.Error.Message}");
    }

    public override void Write(
        Utf8JsonWriter writer,
        EloRatingConfig value,
        JsonSerializerOptions options)
    {
        if (!value.IsInitialized)
        {
            throw new JsonException("Uninitialized EloRatingConfig cannot be serialized.");
        }

        JsonSerializer.Serialize(
            writer,
            new EloRatingConfigDto(value.KFactor, value.ScaleFactor),
            options);
    }

    private readonly record struct EloRatingConfigDto(
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] int KFactor,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] double ScaleFactor);
}

/// <summary>
/// JSON converter enforcing full validation on <see cref="AntiWinTradingConfig"/> round-trip serialization.
/// </summary>
internal sealed class AntiWinTradingConfigJsonConverter : JsonConverter<AntiWinTradingConfig>
{
    public override AntiWinTradingConfig Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        AntiWinTradingConfigDto dto = JsonSerializer.Deserialize<AntiWinTradingConfigDto>(ref reader, options);
        DomainResult<AntiWinTradingConfig> result = AntiWinTradingConfig.Create(
            dto.WindowDuration,
            dto.MaxFullRewardMatchesInWindow,
            dto.MaxRewardedMatchesInWindow,
            dto.DecayFactorPerExcessMatch,
            dto.MinimumCredibleTicks,
            dto.ShortMatchMultiplier);

        return result.IsSuccess
            ? result.Value
            : throw new JsonException($"Invalid AntiWinTradingConfig JSON payload: {result.Error.Message}");
    }

    public override void Write(
        Utf8JsonWriter writer,
        AntiWinTradingConfig value,
        JsonSerializerOptions options)
    {
        if (!value.IsInitialized)
        {
            throw new JsonException("Uninitialized AntiWinTradingConfig cannot be serialized.");
        }

        JsonSerializer.Serialize(
            writer,
            new AntiWinTradingConfigDto(
                value.WindowDuration,
                value.MaxFullRewardMatchesInWindow,
                value.MaxRewardedMatchesInWindow,
                value.DecayFactorPerExcessMatch,
                value.MinimumCredibleTicks,
                value.ShortMatchMultiplier),
            options);
    }

    private readonly record struct AntiWinTradingConfigDto(
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] TimeSpan WindowDuration,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] int MaxFullRewardMatchesInWindow,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] int MaxRewardedMatchesInWindow,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] double DecayFactorPerExcessMatch,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] int MinimumCredibleTicks,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] double ShortMatchMultiplier);
}

/// <summary>
/// JSON converter enforcing full validation on <see cref="RatingCalculationRequest"/> round-trip serialization.
/// </summary>
internal sealed class RatingCalculationRequestJsonConverter : JsonConverter<RatingCalculationRequest>
{
    public override RatingCalculationRequest Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        RatingCalculationRequestDto dto = JsonSerializer.Deserialize<RatingCalculationRequestDto>(ref reader, options);

        try
        {
            return RatingCalculationRequest.Restore(
                dto.FirstPlayerId,
                dto.FirstPlayerRating,
                dto.SecondPlayerId,
                dto.SecondPlayerRating,
                dto.Outcome,
                dto.WinnerId);
        }
        catch (ArgumentException ex)
        {
            throw new JsonException($"Invalid RatingCalculationRequest JSON payload: {ex.Message}", ex);
        }
    }

    public override void Write(
        Utf8JsonWriter writer,
        RatingCalculationRequest value,
        JsonSerializerOptions options)
    {
        JsonSerializer.Serialize(
            writer,
            new RatingCalculationRequestDto(
                value.FirstPlayerId,
                value.FirstPlayerRating,
                value.SecondPlayerId,
                value.SecondPlayerRating,
                value.Outcome,
                value.WinnerId),
            options);
    }

    private readonly record struct RatingCalculationRequestDto(
        [property: JsonRequired] PlayerId FirstPlayerId,
        [property: JsonRequired] Rating FirstPlayerRating,
        [property: JsonRequired] PlayerId SecondPlayerId,
        [property: JsonRequired] Rating SecondPlayerRating,
        [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] BattleOutcome Outcome,
        PlayerId? WinnerId);
}
