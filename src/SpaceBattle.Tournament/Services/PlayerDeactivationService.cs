using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;
using SpaceBattle.Tournament.Persistence;
using SpaceBattle.Tournament.Profiles;

namespace SpaceBattle.Tournament.Services;

/// <summary>
/// Immutable result report returned by <see cref="PlayerDeactivationService"/> (Flow 5.3).
/// </summary>
public sealed record PlayerDeactivationReport
{
    internal PlayerDeactivationReport(
        PlayerId playerId,
        PlayerProfileStatus status,
        Rating? frozenRating,
        bool hasActiveBattle,
        IReadOnlyList<IDomainEvent> domainEvents)
    {
        PlayerId = playerId;
        Status = status;
        FrozenRating = frozenRating;
        HasActiveBattle = hasActiveBattle;
        DomainEvents = domainEvents;
    }

    public PlayerId PlayerId { get; }

    public PlayerProfileStatus Status { get; }

    public Rating? FrozenRating { get; }

    public bool HasActiveBattle { get; }

    public IReadOnlyList<IDomainEvent> DomainEvents { get; }
}

/// <summary>
/// Application service coordinating voluntary player profile deactivation across Context 5 and
/// the Context 2/3 <see cref="IActiveBattleChecker"/> boundary (Flow 5.3).
/// External boundary checks are performed outside repository locks to remain deadlock-free.
/// </summary>
public sealed class PlayerDeactivationService
{
    private readonly IPlayerProfileRepository _profileRepository;
    private readonly IActiveBattleChecker _activeBattleChecker;
    private readonly TimeProvider _timeProvider;

    public PlayerDeactivationService(
        IPlayerProfileRepository profileRepository,
        IActiveBattleChecker activeBattleChecker,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(profileRepository);
        ArgumentNullException.ThrowIfNull(activeBattleChecker);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _profileRepository = profileRepository;
        _activeBattleChecker = activeBattleChecker;
        _timeProvider = timeProvider;
    }

    public DomainResult<PlayerDeactivationReport> RequestDeactivation(PlayerId playerId)
    {
        if (playerId.IsEmpty)
        {
            return DomainResult.Failure<PlayerDeactivationReport>(
                "PlayerDeactivation.EmptyPlayerId",
                "PlayerId cannot be empty.");
        }

        bool hasActiveBattle = _activeBattleChecker.HasActiveBattle(playerId);
        DateTimeOffset occurredAtUtc = _timeProvider.GetUtcNow();

        return _profileRepository.ExecuteAtomic(playerId, scopedRepository =>
        {
            PlayerProfile? profile = scopedRepository.FindById(playerId);
            if (profile is null)
            {
                return DomainResult.Failure<PlayerDeactivationReport>(
                    "PlayerProfile.NotFound",
                    $"Player profile '{playerId}' was not found.");
            }

            DomainResult transitionResult = profile.RequestDeactivation(hasActiveBattle, occurredAtUtc);
            if (transitionResult.IsFailure)
            {
                return DomainResult.Failure<PlayerDeactivationReport>(transitionResult.Error);
            }

            scopedRepository.Save(profile);
            IReadOnlyList<IDomainEvent> domainEvents = profile.DrainDomainEvents();

            return DomainResult.Success(new PlayerDeactivationReport(
                playerId,
                profile.Status,
                profile.FrozenRating,
                hasActiveBattle,
                domainEvents));
        });
    }

    public DomainResult<PlayerDeactivationReport> CompletePendingDeactivation(PlayerId playerId)
    {
        if (playerId.IsEmpty)
        {
            return DomainResult.Failure<PlayerDeactivationReport>(
                "PlayerDeactivation.EmptyPlayerId",
                "PlayerId cannot be empty.");
        }

        bool hasActiveBattle = _activeBattleChecker.HasActiveBattle(playerId);
        DateTimeOffset occurredAtUtc = _timeProvider.GetUtcNow();

        return _profileRepository.ExecuteAtomic(playerId, scopedRepository =>
        {
            PlayerProfile? profile = scopedRepository.FindById(playerId);
            if (profile is null)
            {
                return DomainResult.Failure<PlayerDeactivationReport>(
                    "PlayerProfile.NotFound",
                    $"Player profile '{playerId}' was not found.");
            }

            DomainResult<PlayerProfileDeactivatedEvent> transitionResult =
                profile.CompletePendingDeactivation(hasActiveBattle, occurredAtUtc);
            if (transitionResult.IsFailure)
            {
                return DomainResult.Failure<PlayerDeactivationReport>(transitionResult.Error);
            }

            scopedRepository.Save(profile);
            IReadOnlyList<IDomainEvent> domainEvents = profile.DrainDomainEvents();

            return DomainResult.Success(new PlayerDeactivationReport(
                playerId,
                profile.Status,
                profile.FrozenRating,
                hasActiveBattle,
                domainEvents));
        });
    }
}
