using System.Text.Json.Serialization;

using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.Tournament.Profiles;

/// <summary>
/// Domain event recorded when a rated battle updates a player's rating (Flow 5.1).
/// </summary>
public sealed record PlayerRatingUpdatedEvent : IDomainEvent
{
    [JsonConstructor]
    public PlayerRatingUpdatedEvent(
        Guid eventId,
        DateTimeOffset occurredAtUtc,
        PlayerId playerId,
        PlayerId opponentId,
        SessionId sessionId,
        SeasonId seasonId,
        PlayerMatchOutcome outcome,
        Rating previousRating,
        Rating newRating,
        int rawDelta,
        double antiWinTradingMultiplier)
    {
        if (eventId == Guid.Empty)
        {
            throw new ArgumentException("EventId cannot be empty.", nameof(eventId));
        }

        if (occurredAtUtc == default)
        {
            throw new ArgumentException("OccurredAtUtc cannot be default.", nameof(occurredAtUtc));
        }

        if (playerId.IsEmpty)
        {
            throw new ArgumentException("PlayerId cannot be empty.", nameof(playerId));
        }

        if (opponentId.IsEmpty)
        {
            throw new ArgumentException("OpponentId cannot be empty.", nameof(opponentId));
        }

        if (playerId == opponentId)
        {
            throw new ArgumentException("PlayerId and OpponentId must be distinct.", nameof(opponentId));
        }

        if (sessionId.IsEmpty)
        {
            throw new ArgumentException("SessionId cannot be empty.", nameof(sessionId));
        }

        if (seasonId.IsEmpty)
        {
            throw new ArgumentException("SeasonId cannot be empty.", nameof(seasonId));
        }

        if (!Enum.IsDefined(outcome))
        {
            throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "PlayerMatchOutcome must be a defined value.");
        }

        if (!previousRating.IsInitialized)
        {
            throw new ArgumentException("PreviousRating must be initialized.", nameof(previousRating));
        }

        if (!newRating.IsInitialized)
        {
            throw new ArgumentException("NewRating must be initialized.", nameof(newRating));
        }

        if (!double.IsFinite(antiWinTradingMultiplier) || antiWinTradingMultiplier < 0.0 || antiWinTradingMultiplier > 1.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(antiWinTradingMultiplier),
                antiWinTradingMultiplier,
                "AntiWinTradingMultiplier must be a finite number in [0.0, 1.0].");
        }

        EventId = eventId;
        OccurredAtUtc = occurredAtUtc.ToUniversalTime();
        PlayerId = playerId;
        OpponentId = opponentId;
        SessionId = sessionId;
        SeasonId = seasonId;
        Outcome = outcome;
        PreviousRating = previousRating;
        NewRating = newRating;
        RawDelta = rawDelta;
        AntiWinTradingMultiplier = antiWinTradingMultiplier;
    }

    public Guid EventId { get; }

    public DateTimeOffset OccurredAtUtc { get; }

    public PlayerId PlayerId { get; }

    public PlayerId OpponentId { get; }

    public SessionId SessionId { get; }

    public SeasonId SeasonId { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public PlayerMatchOutcome Outcome { get; }

    public Rating PreviousRating { get; }

    public Rating NewRating { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int RawDelta { get; }

    [JsonIgnore]
    public int AppliedDelta => NewRating.Value - PreviousRating.Value;

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public double AntiWinTradingMultiplier { get; }
}

/// <summary>
/// Domain event recorded when a player requests voluntary profile deactivation (Flow 5.3).
/// </summary>
public sealed record DeactivationRequestedEvent : IDomainEvent
{
    [JsonConstructor]
    public DeactivationRequestedEvent(
        Guid eventId,
        DateTimeOffset occurredAtUtc,
        PlayerId playerId,
        bool hasActiveBattle,
        Rating currentRating)
    {
        if (eventId == Guid.Empty)
        {
            throw new ArgumentException("EventId cannot be empty.", nameof(eventId));
        }

        if (occurredAtUtc == default)
        {
            throw new ArgumentException("OccurredAtUtc cannot be default.", nameof(occurredAtUtc));
        }

        if (playerId.IsEmpty)
        {
            throw new ArgumentException("PlayerId cannot be empty.", nameof(playerId));
        }

        if (!currentRating.IsInitialized)
        {
            throw new ArgumentException("CurrentRating must be initialized.", nameof(currentRating));
        }

        EventId = eventId;
        OccurredAtUtc = occurredAtUtc.ToUniversalTime();
        PlayerId = playerId;
        HasActiveBattle = hasActiveBattle;
        CurrentRating = currentRating;
    }

    public Guid EventId { get; }

    public DateTimeOffset OccurredAtUtc { get; }

    public PlayerId PlayerId { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public bool HasActiveBattle { get; }

    public Rating CurrentRating { get; }
}

/// <summary>
/// Domain event recorded when a player profile is deactivated and its rating is frozen (Flow 5.3).
/// </summary>
public sealed record PlayerProfileDeactivatedEvent : IDomainEvent
{
    [JsonConstructor]
    public PlayerProfileDeactivatedEvent(
        Guid eventId,
        DateTimeOffset occurredAtUtc,
        PlayerId playerId,
        Rating frozenRating)
    {
        if (eventId == Guid.Empty)
        {
            throw new ArgumentException("EventId cannot be empty.", nameof(eventId));
        }

        if (occurredAtUtc == default)
        {
            throw new ArgumentException("OccurredAtUtc cannot be default.", nameof(occurredAtUtc));
        }

        if (playerId.IsEmpty)
        {
            throw new ArgumentException("PlayerId cannot be empty.", nameof(playerId));
        }

        if (!frozenRating.IsInitialized)
        {
            throw new ArgumentException("FrozenRating must be initialized.", nameof(frozenRating));
        }

        EventId = eventId;
        OccurredAtUtc = occurredAtUtc.ToUniversalTime();
        PlayerId = playerId;
        FrozenRating = frozenRating;
    }

    public Guid EventId { get; }

    public DateTimeOffset OccurredAtUtc { get; }

    public PlayerId PlayerId { get; }

    public Rating FrozenRating { get; }
}
