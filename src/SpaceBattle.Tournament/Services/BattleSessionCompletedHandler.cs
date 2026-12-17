using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Tournament.Persistence;
using SpaceBattle.Tournament.Profiles;
using SpaceBattle.Tournament.RatingSystem;

namespace SpaceBattle.Tournament.Services;

/// <summary>
/// Idempotent integration event consumer applying rated battle results to player profiles (Flow 5.1, HS-10).
/// Delegates concurrency control to <see cref="IPlayerProfileRepository.ExecutePairAtomic{TResult}"/>.
/// </summary>
public sealed class BattleSessionCompletedHandler : IIntegrationEventConsumer<BattleSessionCompletedEvent>
{
    private readonly IPlayerProfileRepository _profileRepository;
    private readonly IProcessedSessionStore _processedSessionStore;
    private readonly IRatingCalculator _ratingCalculator;
    private readonly IAntiWinTradingPolicy _antiWinTradingPolicy;
    private readonly TimeProvider _timeProvider;

    public BattleSessionCompletedHandler(
        IPlayerProfileRepository profileRepository,
        IProcessedSessionStore processedSessionStore,
        IRatingCalculator ratingCalculator,
        IAntiWinTradingPolicy antiWinTradingPolicy,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(profileRepository);
        ArgumentNullException.ThrowIfNull(processedSessionStore);
        ArgumentNullException.ThrowIfNull(ratingCalculator);
        ArgumentNullException.ThrowIfNull(antiWinTradingPolicy);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _profileRepository = profileRepository;
        _processedSessionStore = processedSessionStore;
        _ratingCalculator = ratingCalculator;
        _antiWinTradingPolicy = antiWinTradingPolicy;
        _timeProvider = timeProvider;
    }

    public Task HandleAsync(
        BattleSessionCompletedEvent integrationEvent,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _ = Process(integrationEvent);
        return Task.CompletedTask;
    }

    public BattleSessionProcessingReport Process(BattleSessionCompletedEvent integrationEvent)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        if (!integrationEvent.IsRated)
        {
            return BattleSessionProcessingReport.Skipped(
                integrationEvent.SessionId,
                BattleSessionProcessingOutcome.SkippedUnrated);
        }

        if (_processedSessionStore.HasProcessed(integrationEvent.SessionId))
        {
            return BattleSessionProcessingReport.Skipped(
                integrationEvent.SessionId,
                BattleSessionProcessingOutcome.SkippedDuplicateSession);
        }

        return _profileRepository.ExecutePairAtomic(
            integrationEvent.FirstPlayerId,
            integrationEvent.SecondPlayerId,
            scopedRepository => ProcessUnderPairLock(scopedRepository, integrationEvent));
    }

    private BattleSessionProcessingReport ProcessUnderPairLock(
        IPlayerProfileRepository scopedRepository,
        BattleSessionCompletedEvent integrationEvent)
    {
        DateTimeOffset processedAtUtc = _timeProvider.GetUtcNow();

        PlayerProfile firstProfile = scopedRepository.FindById(integrationEvent.FirstPlayerId)
            ?? PlayerProfile.Create(integrationEvent.FirstPlayerId, integrationEvent.OccurredAtUtc).Value;
        PlayerProfile secondProfile = scopedRepository.FindById(integrationEvent.SecondPlayerId)
            ?? PlayerProfile.Create(integrationEvent.SecondPlayerId, integrationEvent.OccurredAtUtc).Value;

        if (firstProfile.HasProcessedSession(integrationEvent.SessionId)
            || secondProfile.HasProcessedSession(integrationEvent.SessionId))
        {
            _ = _processedSessionStore.TryMarkProcessed(integrationEvent.SessionId, processedAtUtc);
            return BattleSessionProcessingReport.Skipped(
                integrationEvent.SessionId,
                BattleSessionProcessingOutcome.SkippedDuplicateSession);
        }

        if (firstProfile.IsDeactivated && secondProfile.IsDeactivated)
        {
            _ = _processedSessionStore.TryMarkProcessed(integrationEvent.SessionId, processedAtUtc);
            return BattleSessionProcessingReport.Skipped(
                integrationEvent.SessionId,
                BattleSessionProcessingOutcome.SkippedAllParticipantsDeactivated);
        }

        RatingCalculationRequest calculationRequest = RatingCalculationRequest.FromEvent(
            integrationEvent,
            firstProfile.CurrentRating,
            secondProfile.CurrentRating);
        RatingCalculationResult calculationResult = _ratingCalculator.Calculate(calculationRequest);

        AntiWinTradingContext antiWinTradingContext = firstProfile.IsDeactivated
            ? new AntiWinTradingContext(
                secondProfile.PlayerId,
                firstProfile.PlayerId,
                integrationEvent.TotalTicks,
                integrationEvent.OccurredAtUtc,
                secondProfile.MatchHistory)
            : new AntiWinTradingContext(
                firstProfile.PlayerId,
                secondProfile.PlayerId,
                integrationEvent.TotalTicks,
                integrationEvent.OccurredAtUtc,
                firstProfile.MatchHistory);
        AntiWinTradingEvaluation antiWinTradingEvaluation = _antiWinTradingPolicy.Evaluate(antiWinTradingContext);

        if (!_processedSessionStore.TryMarkProcessed(integrationEvent.SessionId, processedAtUtc))
        {
            return BattleSessionProcessingReport.Skipped(
                integrationEvent.SessionId,
                BattleSessionProcessingOutcome.SkippedDuplicateSession);
        }

        (PlayerMatchOutcome firstOutcome, PlayerMatchOutcome secondOutcome) = ResolveMatchOutcomes(integrationEvent);

        List<IDomainEvent> domainEvents = [];
        PlayerRatingUpdatedEvent? firstRatingEvent = null;
        PlayerRatingUpdatedEvent? secondRatingEvent = null;

        if (!firstProfile.IsDeactivated)
        {
            firstRatingEvent = firstProfile.ApplyRatedMatch(
                integrationEvent.SessionId,
                integrationEvent.SeasonId,
                integrationEvent.SecondPlayerId,
                firstOutcome,
                calculationResult.FirstPlayerDelta,
                antiWinTradingEvaluation.GainMultiplier,
                integrationEvent.TotalTicks,
                integrationEvent.OccurredAtUtc).Value;
            scopedRepository.Save(firstProfile);
            domainEvents.AddRange(firstProfile.DrainDomainEvents());
        }

        if (!secondProfile.IsDeactivated)
        {
            secondRatingEvent = secondProfile.ApplyRatedMatch(
                integrationEvent.SessionId,
                integrationEvent.SeasonId,
                integrationEvent.FirstPlayerId,
                secondOutcome,
                calculationResult.SecondPlayerDelta,
                antiWinTradingEvaluation.GainMultiplier,
                integrationEvent.TotalTicks,
                integrationEvent.OccurredAtUtc).Value;
            scopedRepository.Save(secondProfile);
            domainEvents.AddRange(secondProfile.DrainDomainEvents());
        }

        return BattleSessionProcessingReport.Processed(
            integrationEvent.SessionId,
            antiWinTradingEvaluation,
            firstRatingEvent,
            secondRatingEvent,
            Array.AsReadOnly(domainEvents.ToArray()));
    }

    private static (PlayerMatchOutcome First, PlayerMatchOutcome Second) ResolveMatchOutcomes(
        BattleSessionCompletedEvent completedEvent)
    {
        if (completedEvent.WinnerId is not { } winnerId)
        {
            return (PlayerMatchOutcome.Draw, PlayerMatchOutcome.Draw);
        }

        return winnerId == completedEvent.FirstPlayerId
            ? (PlayerMatchOutcome.Win, PlayerMatchOutcome.Loss)
            : (PlayerMatchOutcome.Loss, PlayerMatchOutcome.Win);
    }
}
