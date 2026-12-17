using System.Text.Json.Serialization;

using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Tournament.Profiles;

namespace SpaceBattle.Tournament.RatingSystem;

/// <summary>
/// Validated input for calculating raw rating deltas of a completed rated match.
/// </summary>
[JsonConverter(typeof(RatingCalculationRequestJsonConverter))]
public sealed record RatingCalculationRequest
{
    private RatingCalculationRequest(
        PlayerId firstPlayerId,
        Rating firstPlayerRating,
        PlayerId secondPlayerId,
        Rating secondPlayerRating,
        BattleOutcome outcome,
        PlayerId? winnerId)
    {
        FirstPlayerId = firstPlayerId;
        FirstPlayerRating = firstPlayerRating;
        SecondPlayerId = secondPlayerId;
        SecondPlayerRating = secondPlayerRating;
        Outcome = outcome;
        WinnerId = winnerId;
    }

    public PlayerId FirstPlayerId { get; }

    public Rating FirstPlayerRating { get; }

    public PlayerId SecondPlayerId { get; }

    public Rating SecondPlayerRating { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public BattleOutcome Outcome { get; }

    public PlayerId? WinnerId { get; }

    public static RatingCalculationRequest CreateVictory(
        PlayerId firstPlayerId,
        Rating firstPlayerRating,
        PlayerId secondPlayerId,
        Rating secondPlayerRating,
        PlayerId winnerId)
    {
        ValidateParticipants(firstPlayerId, firstPlayerRating, secondPlayerId, secondPlayerRating);

        if (winnerId.IsEmpty)
        {
            throw new ArgumentException("WinnerId cannot be empty for a victory outcome.", nameof(winnerId));
        }

        if (winnerId != firstPlayerId && winnerId != secondPlayerId)
        {
            throw new ArgumentException("WinnerId must match one of the participating players.", nameof(winnerId));
        }

        return new RatingCalculationRequest(
            firstPlayerId,
            firstPlayerRating,
            secondPlayerId,
            secondPlayerRating,
            BattleOutcome.Victory,
            winnerId);
    }

    public static RatingCalculationRequest CreateDraw(
        PlayerId firstPlayerId,
        Rating firstPlayerRating,
        PlayerId secondPlayerId,
        Rating secondPlayerRating)
    {
        ValidateParticipants(firstPlayerId, firstPlayerRating, secondPlayerId, secondPlayerRating);

        return new RatingCalculationRequest(
            firstPlayerId,
            firstPlayerRating,
            secondPlayerId,
            secondPlayerRating,
            BattleOutcome.Draw,
            winnerId: null);
    }

    public static RatingCalculationRequest FromEvent(
        BattleSessionCompletedEvent completedEvent,
        Rating firstPlayerRating,
        Rating secondPlayerRating)
    {
        ArgumentNullException.ThrowIfNull(completedEvent);

        return completedEvent.WinnerId is { } winnerId
            ? CreateVictory(
                completedEvent.FirstPlayerId,
                firstPlayerRating,
                completedEvent.SecondPlayerId,
                secondPlayerRating,
                winnerId)
            : CreateDraw(
                completedEvent.FirstPlayerId,
                firstPlayerRating,
                completedEvent.SecondPlayerId,
                secondPlayerRating);
    }

    internal static RatingCalculationRequest Restore(
        PlayerId firstPlayerId,
        Rating firstPlayerRating,
        PlayerId secondPlayerId,
        Rating secondPlayerRating,
        BattleOutcome outcome,
        PlayerId? winnerId)
    {
        if (outcome == BattleOutcome.Victory)
        {
            if (winnerId is not { } resolvedWinner)
            {
                throw new ArgumentException("WinnerId is required for a victory outcome.", nameof(winnerId));
            }

            return CreateVictory(
                firstPlayerId,
                firstPlayerRating,
                secondPlayerId,
                secondPlayerRating,
                resolvedWinner);
        }

        if (outcome == BattleOutcome.Draw)
        {
            if (winnerId is not null)
            {
                throw new ArgumentException("WinnerId must be null for a draw outcome.", nameof(winnerId));
            }

            return CreateDraw(
                firstPlayerId,
                firstPlayerRating,
                secondPlayerId,
                secondPlayerRating);
        }

        throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "BattleOutcome must be Victory or Draw.");
    }

    private static void ValidateParticipants(
        PlayerId firstPlayerId,
        Rating firstPlayerRating,
        PlayerId secondPlayerId,
        Rating secondPlayerRating)
    {
        if (firstPlayerId.IsEmpty)
        {
            throw new ArgumentException("FirstPlayerId cannot be empty.", nameof(firstPlayerId));
        }

        if (!firstPlayerRating.IsInitialized)
        {
            throw new ArgumentException("FirstPlayerRating must be initialized.", nameof(firstPlayerRating));
        }

        if (secondPlayerId.IsEmpty)
        {
            throw new ArgumentException("SecondPlayerId cannot be empty.", nameof(secondPlayerId));
        }

        if (!secondPlayerRating.IsInitialized)
        {
            throw new ArgumentException("SecondPlayerRating must be initialized.", nameof(secondPlayerRating));
        }

        if (firstPlayerId == secondPlayerId)
        {
            throw new ArgumentException("Participants must be two distinct players.", nameof(secondPlayerId));
        }
    }
}

/// <summary>
/// Calculated raw rating deltas and expected win probabilities for both players.
/// </summary>
public sealed record RatingCalculationResult
{
    [JsonConstructor]
    public RatingCalculationResult(
        int firstPlayerDelta,
        int secondPlayerDelta,
        double firstPlayerExpectedScore,
        double secondPlayerExpectedScore)
    {
        if (!double.IsFinite(firstPlayerExpectedScore) || firstPlayerExpectedScore < 0.0 || firstPlayerExpectedScore > 1.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(firstPlayerExpectedScore),
                firstPlayerExpectedScore,
                "FirstPlayerExpectedScore must be a finite value in [0.0, 1.0].");
        }

        if (!double.IsFinite(secondPlayerExpectedScore) || secondPlayerExpectedScore < 0.0 || secondPlayerExpectedScore > 1.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(secondPlayerExpectedScore),
                secondPlayerExpectedScore,
                "SecondPlayerExpectedScore must be a finite value in [0.0, 1.0].");
        }

        FirstPlayerDelta = firstPlayerDelta;
        SecondPlayerDelta = secondPlayerDelta;
        FirstPlayerExpectedScore = firstPlayerExpectedScore;
        SecondPlayerExpectedScore = secondPlayerExpectedScore;
    }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int FirstPlayerDelta { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int SecondPlayerDelta { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public double FirstPlayerExpectedScore { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public double SecondPlayerExpectedScore { get; }
}
