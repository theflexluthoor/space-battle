namespace SpaceBattle.Rules.Refueling;

/// <summary>
/// Polymorphic State Pattern contract for a single phase of the refueler autopilot FSM
/// (<c>Idle → Approaching → Docking → Transferring → Cooldown</c>, Flow 4.6, HS-8; zero switch).
/// </summary>
public interface IRefuelerState
{
    RefuelerStateKind Kind { get; }

    IRefuelerState Execute(RefuelerStepContext stepContext);
}
