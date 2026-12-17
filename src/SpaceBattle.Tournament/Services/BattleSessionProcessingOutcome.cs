namespace SpaceBattle.Tournament.Services;

/// <summary>
/// Processing outcome for an incoming <c>BattleSessionCompletedEvent</c> in Context 5.
/// </summary>
public enum BattleSessionProcessingOutcome
{
    Processed = 1,
    SkippedUnrated = 2,
    SkippedDuplicateSession = 3,
    SkippedAllParticipantsDeactivated = 4,
}
