namespace SpaceBattle.BattleCore.Extensions;

/// <summary>
/// Synchronous extension hook executed by <see cref="Session.BattleSession"/> at deterministic tick phases (Flows 4.4-4.7).
/// </summary>
public interface ITickPhaseHook
{
    void OnTickPhase(ITickPhaseContext context);
}
