using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.Tournament.Profiles;

/// <summary>
/// Parameter object passed to <see cref="IPlayerProfileState"/> for applying a validated rated match.
/// </summary>
internal readonly record struct RatedMatchApplication(
    SessionId SessionId,
    SeasonId SeasonId,
    PlayerId OpponentId,
    PlayerMatchOutcome Outcome,
    int RawDelta,
    double AntiWinTradingMultiplier,
    int TotalTicks,
    DateTimeOffset OccurredAtUtc,
    Guid EventId);

/// <summary>
/// Polymorphic State Pattern contract encapsulating <see cref="PlayerProfile"/> lifecycle transitions without switches.
/// </summary>
internal interface IPlayerProfileState
{
    PlayerProfileStatus Status { get; }

    DomainResult<PlayerRatingUpdatedEvent> ApplyRatedMatch(
        PlayerProfile profile,
        RatedMatchApplication application);

    DomainResult RequestDeactivation(
        PlayerProfile profile,
        bool hasActiveBattle,
        DateTimeOffset occurredAtUtc,
        Guid requestEventId,
        Guid deactivatedEventId);

    DomainResult<PlayerProfileDeactivatedEvent> CompletePendingDeactivation(
        PlayerProfile profile,
        bool hasActiveBattle,
        DateTimeOffset occurredAtUtc,
        Guid eventId);

    DomainResult ValidateRestoredInvariants(
        Rating currentRating,
        Rating? frozenRating,
        DateTimeOffset createdAtUtc,
        DateTimeOffset? deactivationRequestedAtUtc,
        DateTimeOffset? deactivatedAtUtc);
}
