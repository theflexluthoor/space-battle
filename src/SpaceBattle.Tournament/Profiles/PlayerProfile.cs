using System.Text.Json.Serialization;

using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.Tournament.Profiles;

/// <summary>
/// Single-threaded aggregate root representing a tournament player's rating profile,
/// rated match history, and voluntary deactivation lifecycle (Flows 5.1, 5.3).
/// </summary>
[JsonConverter(typeof(PlayerProfileJsonConverter))]
public sealed class PlayerProfile
{
    private readonly List<PlayerRatedMatchEntry> _matchHistory;
    private readonly HashSet<SessionId> _processedSessions;
    private readonly List<IDomainEvent> _domainEvents = [];
    private IPlayerProfileState _state;

    private PlayerProfile(
        PlayerId playerId,
        Rating currentRating,
        Rating? frozenRating,
        IPlayerProfileState state,
        DateTimeOffset createdAtUtc,
        DateTimeOffset? deactivationRequestedAtUtc,
        DateTimeOffset? deactivatedAtUtc,
        List<PlayerRatedMatchEntry> matchHistory,
        HashSet<SessionId> processedSessions)
    {
        PlayerId = playerId;
        CurrentRating = currentRating;
        FrozenRating = frozenRating;
        _state = state;
        CreatedAtUtc = createdAtUtc;
        DeactivationRequestedAtUtc = deactivationRequestedAtUtc;
        DeactivatedAtUtc = deactivatedAtUtc;
        _matchHistory = matchHistory;
        _processedSessions = processedSessions;
    }

    public PlayerId PlayerId { get; }

    public Rating CurrentRating { get; private set; }

    public Rating? FrozenRating { get; private set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public PlayerProfileStatus Status => _state.Status;

    [JsonIgnore]
    public bool IsDeactivated => _state.Status == PlayerProfileStatus.Deactivated;

    public DateTimeOffset CreatedAtUtc { get; }

    public DateTimeOffset? DeactivationRequestedAtUtc { get; private set; }

    public DateTimeOffset? DeactivatedAtUtc { get; private set; }

    public IReadOnlyList<PlayerRatedMatchEntry> MatchHistory => Array.AsReadOnly(_matchHistory.ToArray());

    [JsonIgnore]
    public IReadOnlyList<IDomainEvent> DomainEvents => Array.AsReadOnly(_domainEvents.ToArray());

    public static DomainResult<PlayerProfile> Create(
        PlayerId playerId,
        DateTimeOffset createdAtUtc,
        Rating? initialRating = null)
    {
        if (playerId.IsEmpty)
        {
            return DomainResult.Failure<PlayerProfile>(
                "PlayerProfile.EmptyPlayerId",
                "PlayerId cannot be empty.");
        }

        if (createdAtUtc == default)
        {
            return DomainResult.Failure<PlayerProfile>(
                "PlayerProfile.InvalidTimestamp",
                "CreatedAtUtc cannot be default.");
        }

        Rating resolvedRating = initialRating ?? Rating.DefaultInitial;
        if (!resolvedRating.IsInitialized)
        {
            return DomainResult.Failure<PlayerProfile>(
                "PlayerProfile.InvalidInitialRating",
                "InitialRating must be initialized and at least 100.");
        }

        return DomainResult.Success(new PlayerProfile(
            playerId,
            resolvedRating,
            frozenRating: null,
            PlayerProfileStates.Active,
            createdAtUtc.ToUniversalTime(),
            deactivationRequestedAtUtc: null,
            deactivatedAtUtc: null,
            matchHistory: [],
            processedSessions: []));
    }

    public static DomainResult<PlayerProfile> Restore(
        PlayerId playerId,
        Rating currentRating,
        Rating? frozenRating,
        PlayerProfileStatus status,
        DateTimeOffset createdAtUtc,
        DateTimeOffset? deactivationRequestedAtUtc,
        DateTimeOffset? deactivatedAtUtc,
        IReadOnlyList<PlayerRatedMatchEntry>? matchHistory)
    {
        if (playerId.IsEmpty)
        {
            return DomainResult.Failure<PlayerProfile>(
                "PlayerProfile.EmptyPlayerId",
                "PlayerId cannot be empty.");
        }

        if (!currentRating.IsInitialized)
        {
            return DomainResult.Failure<PlayerProfile>(
                "PlayerProfile.InvalidCurrentRating",
                "CurrentRating must be initialized.");
        }

        if (createdAtUtc == default)
        {
            return DomainResult.Failure<PlayerProfile>(
                "PlayerProfile.InvalidTimestamp",
                "CreatedAtUtc cannot be default.");
        }

        if (!PlayerProfileStates.TryResolve(status, out IPlayerProfileState? resolvedState))
        {
            return DomainResult.Failure<PlayerProfile>(
                "PlayerProfile.InvalidStatus",
                "PlayerProfileStatus must be a defined lifecycle status.");
        }

        DateTimeOffset normalizedCreatedAtUtc = createdAtUtc.ToUniversalTime();
        DomainResult stateValidation = resolvedState.ValidateRestoredInvariants(
            currentRating,
            frozenRating,
            normalizedCreatedAtUtc,
            deactivationRequestedAtUtc,
            deactivatedAtUtc);
        if (stateValidation.IsFailure)
        {
            return DomainResult.Failure<PlayerProfile>(stateValidation.Error);
        }

        if (matchHistory is null)
        {
            return DomainResult.Failure<PlayerProfile>(
                "PlayerProfile.MissingMatchHistory",
                "MatchHistory cannot be null.");
        }

        List<PlayerRatedMatchEntry> restoredHistory = new(matchHistory.Count);
        HashSet<SessionId> restoredSessions = [];

        foreach (PlayerRatedMatchEntry? entry in matchHistory)
        {
            if (entry is null)
            {
                return DomainResult.Failure<PlayerProfile>(
                    "PlayerProfile.NullMatchEntry",
                    "MatchHistory cannot contain null entries.");
            }

            if (entry.OpponentId == playerId)
            {
                return DomainResult.Failure<PlayerProfile>(
                    "PlayerProfile.SelfOpponent",
                    "A player cannot record a match against themselves.");
            }

            if (!restoredSessions.Add(entry.SessionId))
            {
                return DomainResult.Failure<PlayerProfile>(
                    "PlayerProfile.DuplicateSession",
                    $"MatchHistory contains duplicate SessionId '{entry.SessionId}'.");
            }

            restoredHistory.Add(entry);
        }

        return DomainResult.Success(new PlayerProfile(
            playerId,
            currentRating,
            frozenRating,
            resolvedState,
            normalizedCreatedAtUtc,
            deactivationRequestedAtUtc?.ToUniversalTime(),
            deactivatedAtUtc?.ToUniversalTime(),
            restoredHistory,
            restoredSessions));
    }

    public bool HasProcessedSession(SessionId sessionId)
    {
        return !sessionId.IsEmpty && _processedSessions.Contains(sessionId);
    }

    public DomainResult<PlayerRatingUpdatedEvent> ApplyRatedMatch(
        SessionId sessionId,
        SeasonId seasonId,
        PlayerId opponentId,
        PlayerMatchOutcome outcome,
        int rawDelta,
        double antiWinTradingMultiplier,
        int totalTicks,
        DateTimeOffset occurredAtUtc,
        Guid? eventId = null)
    {
        if (sessionId.IsEmpty)
        {
            return DomainResult.Failure<PlayerRatingUpdatedEvent>(
                "PlayerProfile.EmptySessionId",
                "SessionId cannot be empty.");
        }

        if (seasonId.IsEmpty)
        {
            return DomainResult.Failure<PlayerRatingUpdatedEvent>(
                "PlayerProfile.EmptySeasonId",
                "SeasonId cannot be empty.");
        }

        if (opponentId.IsEmpty)
        {
            return DomainResult.Failure<PlayerRatingUpdatedEvent>(
                "PlayerProfile.EmptyOpponentId",
                "OpponentId cannot be empty.");
        }

        if (opponentId == PlayerId)
        {
            return DomainResult.Failure<PlayerRatingUpdatedEvent>(
                "PlayerProfile.SelfOpponent",
                "OpponentId must be different from PlayerId.");
        }

        if (!Enum.IsDefined(outcome))
        {
            return DomainResult.Failure<PlayerRatingUpdatedEvent>(
                "PlayerProfile.InvalidOutcome",
                "PlayerMatchOutcome must be a defined value.");
        }

        if (!double.IsFinite(antiWinTradingMultiplier) || antiWinTradingMultiplier < 0.0 || antiWinTradingMultiplier > 1.0)
        {
            return DomainResult.Failure<PlayerRatingUpdatedEvent>(
                "PlayerProfile.InvalidAntiWinTradingMultiplier",
                "AntiWinTradingMultiplier must be a finite value in [0.0, 1.0].");
        }

        if (totalTicks < 0)
        {
            return DomainResult.Failure<PlayerRatingUpdatedEvent>(
                "PlayerProfile.NegativeTotalTicks",
                "TotalTicks cannot be negative.");
        }

        if (occurredAtUtc == default)
        {
            return DomainResult.Failure<PlayerRatingUpdatedEvent>(
                "PlayerProfile.InvalidTimestamp",
                "OccurredAtUtc cannot be default.");
        }

        DomainResult<Guid> resolvedEventId = ResolveEventId(eventId);
        if (resolvedEventId.IsFailure)
        {
            return DomainResult.Failure<PlayerRatingUpdatedEvent>(resolvedEventId.Error);
        }

        RatedMatchApplication application = new(
            sessionId,
            seasonId,
            opponentId,
            outcome,
            rawDelta,
            antiWinTradingMultiplier,
            totalTicks,
            occurredAtUtc.ToUniversalTime(),
            resolvedEventId.Value);

        return _state.ApplyRatedMatch(this, application);
    }

    public DomainResult RequestDeactivation(
        bool hasActiveBattle,
        DateTimeOffset occurredAtUtc,
        Guid? requestEventId = null,
        Guid? deactivatedEventId = null)
    {
        if (occurredAtUtc == default)
        {
            return DomainResult.Failure(
                "PlayerProfile.InvalidTimestamp",
                "OccurredAtUtc cannot be default.");
        }

        DateTimeOffset normalizedOccurredAtUtc = occurredAtUtc.ToUniversalTime();
        if (normalizedOccurredAtUtc < CreatedAtUtc)
        {
            return DomainResult.Failure(
                "PlayerProfile.InvalidTimestamp",
                "OccurredAtUtc cannot precede CreatedAtUtc.");
        }

        if (DeactivationRequestedAtUtc is { } requestedAtUtc && normalizedOccurredAtUtc < requestedAtUtc)
        {
            return DomainResult.Failure(
                "PlayerProfile.InvalidTimestamp",
                "OccurredAtUtc cannot precede DeactivationRequestedAtUtc.");
        }

        DomainResult<Guid> resolvedRequestEventId = ResolveEventId(requestEventId);
        if (resolvedRequestEventId.IsFailure)
        {
            return DomainResult.Failure(resolvedRequestEventId.Error);
        }

        DomainResult<Guid> resolvedDeactivatedEventId = ResolveEventId(deactivatedEventId);
        if (resolvedDeactivatedEventId.IsFailure)
        {
            return DomainResult.Failure(resolvedDeactivatedEventId.Error);
        }

        if (resolvedRequestEventId.Value == resolvedDeactivatedEventId.Value)
        {
            return DomainResult.Failure(
                "PlayerProfile.DuplicateEventId",
                "RequestEventId and DeactivatedEventId must be distinct.");
        }

        return _state.RequestDeactivation(
            this,
            hasActiveBattle,
            normalizedOccurredAtUtc,
            resolvedRequestEventId.Value,
            resolvedDeactivatedEventId.Value);
    }

    public DomainResult<PlayerProfileDeactivatedEvent> CompletePendingDeactivation(
        bool hasActiveBattle,
        DateTimeOffset occurredAtUtc,
        Guid? eventId = null)
    {
        if (occurredAtUtc == default)
        {
            return DomainResult.Failure<PlayerProfileDeactivatedEvent>(
                "PlayerProfile.InvalidTimestamp",
                "OccurredAtUtc cannot be default.");
        }

        DateTimeOffset normalizedOccurredAtUtc = occurredAtUtc.ToUniversalTime();
        if (DeactivationRequestedAtUtc is { } requestedAtUtc && normalizedOccurredAtUtc < requestedAtUtc)
        {
            return DomainResult.Failure<PlayerProfileDeactivatedEvent>(
                "PlayerProfile.InvalidTimestamp",
                "OccurredAtUtc cannot precede DeactivationRequestedAtUtc.");
        }

        DomainResult<Guid> resolvedEventId = ResolveEventId(eventId);
        if (resolvedEventId.IsFailure)
        {
            return DomainResult.Failure<PlayerProfileDeactivatedEvent>(resolvedEventId.Error);
        }

        return _state.CompletePendingDeactivation(
            this,
            hasActiveBattle,
            normalizedOccurredAtUtc,
            resolvedEventId.Value);
    }

    public PlayerRatedMatchHistory CreateMatchHistoryReadModel()
    {
        return PlayerRatedMatchHistory.FromProfile(this);
    }

    public IReadOnlyList<IDomainEvent> DrainDomainEvents()
    {
        if (_domainEvents.Count == 0)
        {
            return Array.AsReadOnly(Array.Empty<IDomainEvent>());
        }

        IDomainEvent[] drained = _domainEvents.ToArray();
        _domainEvents.Clear();
        return Array.AsReadOnly(drained);
    }

    internal DomainResult<PlayerRatingUpdatedEvent> CommitRatedMatch(RatedMatchApplication application)
    {
        if (!_processedSessions.Add(application.SessionId))
        {
            return DomainResult.Failure<PlayerRatingUpdatedEvent>(
                "PlayerProfile.DuplicateSession",
                $"Session '{application.SessionId}' has already been applied to this profile.");
        }

        Rating previousRating = CurrentRating;
        int scaledDelta = (int)Math.Truncate(application.RawDelta * application.AntiWinTradingMultiplier);
        Rating updatedRating = previousRating.ApplyDelta(scaledDelta);
        CurrentRating = updatedRating;

        PlayerRatedMatchEntry entry = new(
            application.SessionId,
            application.SeasonId,
            application.OpponentId,
            application.Outcome,
            previousRating,
            updatedRating,
            application.RawDelta,
            application.AntiWinTradingMultiplier,
            application.TotalTicks,
            application.OccurredAtUtc);
        _matchHistory.Add(entry);

        PlayerRatingUpdatedEvent ratingUpdatedEvent = new(
            application.EventId,
            application.OccurredAtUtc,
            PlayerId,
            application.OpponentId,
            application.SessionId,
            application.SeasonId,
            application.Outcome,
            previousRating,
            updatedRating,
            application.RawDelta,
            application.AntiWinTradingMultiplier);
        _domainEvents.Add(ratingUpdatedEvent);

        return DomainResult.Success(ratingUpdatedEvent);
    }

    internal void TransitionToDeactivationRequested(DateTimeOffset occurredAtUtc, Guid requestEventId)
    {
        _state = PlayerProfileStates.DeactivationRequested;
        DeactivationRequestedAtUtc = occurredAtUtc;

        _domainEvents.Add(new DeactivationRequestedEvent(
            requestEventId,
            occurredAtUtc,
            PlayerId,
            hasActiveBattle: true,
            CurrentRating));
    }

    internal void TransitionDirectlyToDeactivated(
        DateTimeOffset occurredAtUtc,
        Guid requestEventId,
        Guid deactivatedEventId)
    {
        DeactivationRequestedAtUtc = occurredAtUtc;

        _domainEvents.Add(new DeactivationRequestedEvent(
            requestEventId,
            occurredAtUtc,
            PlayerId,
            hasActiveBattle: false,
            CurrentRating));

        _ = FinalizeDeactivation(occurredAtUtc, deactivatedEventId);
    }

    internal PlayerProfileDeactivatedEvent FinalizeDeactivation(DateTimeOffset occurredAtUtc, Guid deactivatedEventId)
    {
        _state = PlayerProfileStates.Deactivated;
        FrozenRating = CurrentRating;
        DeactivatedAtUtc = occurredAtUtc;

        PlayerProfileDeactivatedEvent deactivatedEvent = new(
            deactivatedEventId,
            occurredAtUtc,
            PlayerId,
            FrozenRating.Value);
        _domainEvents.Add(deactivatedEvent);

        return deactivatedEvent;
    }

    private static DomainResult<Guid> ResolveEventId(Guid? eventId)
    {
        if (eventId is null)
        {
            return DomainResult.Success(Guid.NewGuid());
        }

        if (eventId.Value == Guid.Empty)
        {
            return DomainResult.Failure<Guid>(
                "PlayerProfile.EmptyEventId",
                "EventId cannot be empty.");
        }

        return DomainResult.Success(eventId.Value);
    }
}
