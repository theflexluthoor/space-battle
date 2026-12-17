using System.Text.Json.Serialization;

using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.BattleCore.Policies;

/// <summary>
/// Immutable battle outcome evaluation guaranteeing legal state combinations (Flow 3.11).
/// </summary>
[JsonConverter(typeof(BattleOutcomeEvaluationJsonConverter))]
public sealed record BattleOutcomeEvaluation
{
    private static readonly BattleOutcomeEvaluation CachedInProgress = new(
        VictoryEvaluationStatus.InProgress,
        winnerFleetId: null,
        winnerPlayerId: null,
        drawReason: null);

    private BattleOutcomeEvaluation(
        VictoryEvaluationStatus status,
        FleetId? winnerFleetId,
        PlayerId? winnerPlayerId,
        VictoryDrawReason? drawReason)
    {
        Status = status;
        WinnerFleetId = winnerFleetId;
        WinnerPlayerId = winnerPlayerId;
        DrawReason = drawReason;
    }

    public VictoryEvaluationStatus Status { get; }

    public FleetId? WinnerFleetId { get; }

    public PlayerId? WinnerPlayerId { get; }

    public VictoryDrawReason? DrawReason { get; }

    [JsonIgnore]
    public bool IsFinished => Status != VictoryEvaluationStatus.InProgress;

    public static BattleOutcomeEvaluation InProgress()
    {
        return CachedInProgress;
    }

    public static BattleOutcomeEvaluation Victory(FleetId winnerFleetId, PlayerId winnerPlayerId)
    {
        if (winnerFleetId.IsEmpty)
        {
            throw new ArgumentException("WinnerFleetId cannot be empty.", nameof(winnerFleetId));
        }

        if (winnerPlayerId.IsEmpty)
        {
            throw new ArgumentException("WinnerPlayerId cannot be empty.", nameof(winnerPlayerId));
        }

        return new BattleOutcomeEvaluation(
            VictoryEvaluationStatus.Victory,
            winnerFleetId,
            winnerPlayerId,
            drawReason: null);
    }

    public static BattleOutcomeEvaluation Draw(VictoryDrawReason reason)
    {
        if (!Enum.IsDefined(reason))
        {
            throw new ArgumentOutOfRangeException(nameof(reason), reason, "Unsupported draw reason.");
        }

        return new BattleOutcomeEvaluation(
            VictoryEvaluationStatus.Draw,
            winnerFleetId: null,
            winnerPlayerId: null,
            drawReason: reason);
    }
}
