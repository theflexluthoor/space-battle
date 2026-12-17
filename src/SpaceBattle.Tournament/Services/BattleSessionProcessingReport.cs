using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Tournament.Profiles;
using SpaceBattle.Tournament.RatingSystem;

namespace SpaceBattle.Tournament.Services;

/// <summary>
/// Immutable execution report returned by <see cref="BattleSessionCompletedHandler"/>.
/// </summary>
public sealed record BattleSessionProcessingReport
{
    private BattleSessionProcessingReport(
        SessionId sessionId,
        BattleSessionProcessingOutcome outcome,
        AntiWinTradingEvaluation? antiWinTradingEvaluation,
        PlayerRatingUpdatedEvent? firstPlayerRatingUpdated,
        PlayerRatingUpdatedEvent? secondPlayerRatingUpdated,
        IReadOnlyList<IDomainEvent> domainEvents)
    {
        SessionId = sessionId;
        Outcome = outcome;
        AntiWinTradingEvaluation = antiWinTradingEvaluation;
        FirstPlayerRatingUpdated = firstPlayerRatingUpdated;
        SecondPlayerRatingUpdated = secondPlayerRatingUpdated;
        DomainEvents = domainEvents;
    }

    public SessionId SessionId { get; }

    public BattleSessionProcessingOutcome Outcome { get; }

    public AntiWinTradingEvaluation? AntiWinTradingEvaluation { get; }

    public PlayerRatingUpdatedEvent? FirstPlayerRatingUpdated { get; }

    public PlayerRatingUpdatedEvent? SecondPlayerRatingUpdated { get; }

    public IReadOnlyList<IDomainEvent> DomainEvents { get; }

    internal static BattleSessionProcessingReport Skipped(
        SessionId sessionId,
        BattleSessionProcessingOutcome outcome)
    {
        return new BattleSessionProcessingReport(
            sessionId,
            outcome,
            antiWinTradingEvaluation: null,
            firstPlayerRatingUpdated: null,
            secondPlayerRatingUpdated: null,
            Array.AsReadOnly(Array.Empty<IDomainEvent>()));
    }

    internal static BattleSessionProcessingReport Processed(
        SessionId sessionId,
        AntiWinTradingEvaluation antiWinTradingEvaluation,
        PlayerRatingUpdatedEvent? firstPlayerRatingUpdated,
        PlayerRatingUpdatedEvent? secondPlayerRatingUpdated,
        IReadOnlyList<IDomainEvent> domainEvents)
    {
        return new BattleSessionProcessingReport(
            sessionId,
            BattleSessionProcessingOutcome.Processed,
            antiWinTradingEvaluation,
            firstPlayerRatingUpdated,
            secondPlayerRatingUpdated,
            domainEvents);
    }
}
