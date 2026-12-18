using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;

using SpaceBattle.Contracts.Results;

namespace SpaceBattle.Tournament.Profiles;

/// <summary>
/// Stateless polymorphic state implementations for <see cref="PlayerProfile"/> lifecycle transitions.
/// </summary>
internal static class PlayerProfileStates
{
    internal static readonly IPlayerProfileState Active = new ActivePlayerProfileState();

    internal static readonly IPlayerProfileState DeactivationRequested = new DeactivationRequestedPlayerProfileState();

    internal static readonly IPlayerProfileState Deactivated = new DeactivatedPlayerProfileState();

    private static readonly FrozenDictionary<PlayerProfileStatus, IPlayerProfileState> ByStatus =
        new Dictionary<PlayerProfileStatus, IPlayerProfileState>
        {
            [PlayerProfileStatus.Active] = Active,
            [PlayerProfileStatus.DeactivationRequested] = DeactivationRequested,
            [PlayerProfileStatus.Deactivated] = Deactivated,
        }.ToFrozenDictionary();

    internal static bool TryResolve(
        PlayerProfileStatus status,
        [NotNullWhen(true)] out IPlayerProfileState? state)
    {
        return ByStatus.TryGetValue(status, out state);
    }

    private sealed class ActivePlayerProfileState : IPlayerProfileState
    {
        public PlayerProfileStatus Status => PlayerProfileStatus.Active;

        public DomainResult<PlayerRatingUpdatedEvent> ApplyRatedMatch(
            PlayerProfile profile,
            RatedMatchApplication application)
        {
            return profile.CommitRatedMatch(application);
        }

        public DomainResult RequestDeactivation(
            PlayerProfile profile,
            bool hasActiveBattle,
            DateTimeOffset occurredAtUtc,
            Guid requestEventId,
            Guid deactivatedEventId)
        {
            if (hasActiveBattle)
            {
                profile.TransitionToDeactivationRequested(occurredAtUtc, requestEventId);
                return DomainResult.Success();
            }

            profile.TransitionDirectlyToDeactivated(occurredAtUtc, requestEventId, deactivatedEventId);
            return DomainResult.Success();
        }

        public DomainResult<PlayerProfileDeactivatedEvent> CompletePendingDeactivation(
            PlayerProfile profile,
            bool hasActiveBattle,
            DateTimeOffset occurredAtUtc,
            Guid eventId)
        {
            return DomainResult.Failure<PlayerProfileDeactivatedEvent>(
                "PlayerProfile.DeactivationNotRequested",
                "Cannot finalize deactivation because deactivation has not been requested.");
        }

        public DomainResult ValidateRestoredInvariants(
            Rating currentRating,
            Rating? frozenRating,
            DateTimeOffset createdAtUtc,
            DateTimeOffset? deactivationRequestedAtUtc,
            DateTimeOffset? deactivatedAtUtc)
        {
            if (frozenRating is not null)
            {
                return DomainResult.Failure(
                    "PlayerProfile.InvalidFrozenRating",
                    "An active player profile cannot have a frozen rating.");
            }

            if (deactivationRequestedAtUtc is not null)
            {
                return DomainResult.Failure(
                    "PlayerProfile.InvalidDeactivationTimestamp",
                    "An active player profile cannot have DeactivationRequestedAtUtc.");
            }

            if (deactivatedAtUtc is not null)
            {
                return DomainResult.Failure(
                    "PlayerProfile.InvalidDeactivatedTimestamp",
                    "An active player profile cannot have DeactivatedAtUtc.");
            }

            return DomainResult.Success();
        }
    }

    private sealed class DeactivationRequestedPlayerProfileState : IPlayerProfileState
    {
        public PlayerProfileStatus Status => PlayerProfileStatus.DeactivationRequested;

        public DomainResult<PlayerRatingUpdatedEvent> ApplyRatedMatch(
            PlayerProfile profile,
            RatedMatchApplication application)
        {
            return profile.CommitRatedMatch(application);
        }

        public DomainResult RequestDeactivation(
            PlayerProfile profile,
            bool hasActiveBattle,
            DateTimeOffset occurredAtUtc,
            Guid requestEventId,
            Guid deactivatedEventId)
        {
            if (hasActiveBattle)
            {
                return DomainResult.Failure(
                    "PlayerProfile.DeactivationAlreadyRequested",
                    "Deactivation is already pending completion of an active battle.");
            }

            _ = profile.FinalizeDeactivation(occurredAtUtc, deactivatedEventId);
            return DomainResult.Success();
        }

        public DomainResult<PlayerProfileDeactivatedEvent> CompletePendingDeactivation(
            PlayerProfile profile,
            bool hasActiveBattle,
            DateTimeOffset occurredAtUtc,
            Guid eventId)
        {
            if (hasActiveBattle)
            {
                return DomainResult.Failure<PlayerProfileDeactivatedEvent>(
                    "PlayerProfile.ActiveBattleInProgress",
                    "Cannot finalize deactivation while an active battle is still in progress.");
            }

            return DomainResult.Success(profile.FinalizeDeactivation(occurredAtUtc, eventId));
        }

        public DomainResult ValidateRestoredInvariants(
            Rating currentRating,
            Rating? frozenRating,
            DateTimeOffset createdAtUtc,
            DateTimeOffset? deactivationRequestedAtUtc,
            DateTimeOffset? deactivatedAtUtc)
        {
            if (frozenRating is not null)
            {
                return DomainResult.Failure(
                    "PlayerProfile.InvalidFrozenRating",
                    "A pending-deactivation profile cannot have a frozen rating yet.");
            }

            if (deactivationRequestedAtUtc is null || deactivationRequestedAtUtc.Value == default)
            {
                return DomainResult.Failure(
                    "PlayerProfile.MissingDeactivationTimestamp",
                    "DeactivationRequestedAtUtc is required for a pending-deactivation profile.");
            }

            if (deactivationRequestedAtUtc.Value.ToUniversalTime() < createdAtUtc)
            {
                return DomainResult.Failure(
                    "PlayerProfile.InvalidDeactivationTimestamp",
                    "DeactivationRequestedAtUtc cannot precede CreatedAtUtc.");
            }

            if (deactivatedAtUtc is not null)
            {
                return DomainResult.Failure(
                    "PlayerProfile.InvalidDeactivatedTimestamp",
                    "A pending-deactivation profile cannot have DeactivatedAtUtc.");
            }

            return DomainResult.Success();
        }
    }

    private sealed class DeactivatedPlayerProfileState : IPlayerProfileState
    {
        public PlayerProfileStatus Status => PlayerProfileStatus.Deactivated;

        public DomainResult<PlayerRatingUpdatedEvent> ApplyRatedMatch(
            PlayerProfile profile,
            RatedMatchApplication application)
        {
            return DomainResult.Failure<PlayerRatingUpdatedEvent>(
                "PlayerProfile.AlreadyDeactivated",
                "Cannot update rating of a deactivated player profile because its rating is frozen.");
        }

        public DomainResult RequestDeactivation(
            PlayerProfile profile,
            bool hasActiveBattle,
            DateTimeOffset occurredAtUtc,
            Guid requestEventId,
            Guid deactivatedEventId)
        {
            return DomainResult.Failure(
                "PlayerProfile.AlreadyDeactivated",
                "Player profile is already deactivated.");
        }

        public DomainResult<PlayerProfileDeactivatedEvent> CompletePendingDeactivation(
            PlayerProfile profile,
            bool hasActiveBattle,
            DateTimeOffset occurredAtUtc,
            Guid eventId)
        {
            return DomainResult.Failure<PlayerProfileDeactivatedEvent>(
                "PlayerProfile.AlreadyDeactivated",
                "Player profile is already deactivated.");
        }

        public DomainResult ValidateRestoredInvariants(
            Rating currentRating,
            Rating? frozenRating,
            DateTimeOffset createdAtUtc,
            DateTimeOffset? deactivationRequestedAtUtc,
            DateTimeOffset? deactivatedAtUtc)
        {
            if (frozenRating is null || !frozenRating.Value.IsInitialized || frozenRating.Value != currentRating)
            {
                return DomainResult.Failure(
                    "PlayerProfile.InvalidFrozenRating",
                    "A deactivated profile must have a FrozenRating equal to its CurrentRating.");
            }

            if (deactivationRequestedAtUtc is null || deactivationRequestedAtUtc.Value == default)
            {
                return DomainResult.Failure(
                    "PlayerProfile.MissingDeactivationTimestamp",
                    "DeactivationRequestedAtUtc is required for a deactivated profile.");
            }

            DateTimeOffset requestedUtc = deactivationRequestedAtUtc.Value.ToUniversalTime();
            if (requestedUtc < createdAtUtc)
            {
                return DomainResult.Failure(
                    "PlayerProfile.InvalidDeactivationTimestamp",
                    "DeactivationRequestedAtUtc cannot precede CreatedAtUtc.");
            }

            if (deactivatedAtUtc is null || deactivatedAtUtc.Value == default)
            {
                return DomainResult.Failure(
                    "PlayerProfile.MissingDeactivatedTimestamp",
                    "DeactivatedAtUtc is required for a deactivated profile.");
            }

            if (deactivatedAtUtc.Value.ToUniversalTime() < requestedUtc)
            {
                return DomainResult.Failure(
                    "PlayerProfile.InvalidDeactivatedTimestamp",
                    "DeactivatedAtUtc cannot precede DeactivationRequestedAtUtc.");
            }

            return DomainResult.Success();
        }
    }
}
