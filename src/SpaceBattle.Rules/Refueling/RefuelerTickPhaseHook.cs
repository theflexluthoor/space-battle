using SpaceBattle.BattleCore.Extensions;

namespace SpaceBattle.Rules.Refueling;

/// <summary>
/// Tick phase hook advancing <see cref="RefuelerAutopilot"/> during <see cref="TickPhase.EnvironmentMovement"/>
/// via table-driven phase dispatch (Flow 4.6, HS-8; OCP + zero switch).
/// </summary>
public sealed class RefuelerTickPhaseHook : ITickPhaseHook
{
    private readonly Dictionary<TickPhase, Action<ITickPhaseContext>> _phaseHandlers;

    public RefuelerTickPhaseHook(RefuelerAutopilot autopilot)
    {
        ArgumentNullException.ThrowIfNull(autopilot);

        _phaseHandlers = new Dictionary<TickPhase, Action<ITickPhaseContext>>
        {
            [TickPhase.EnvironmentMovement] = autopilot.Advance,
        };
    }

    public void OnTickPhase(ITickPhaseContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (_phaseHandlers.TryGetValue(context.Phase, out Action<ITickPhaseContext>? handler))
        {
            handler(context);
        }
    }
}
