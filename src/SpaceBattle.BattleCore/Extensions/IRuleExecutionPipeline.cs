namespace SpaceBattle.BattleCore.Extensions;

/// <summary>
/// Unified extension port bridging BattleCore (Context 3) to optional dynamic rule engines (Context 4) via DIP/OCP.
/// </summary>
public interface IRuleExecutionPipeline : IBattleActionInterceptor, ITickPhaseHook
{
}
