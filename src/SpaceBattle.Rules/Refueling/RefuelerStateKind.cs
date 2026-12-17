namespace SpaceBattle.Rules.Refueling;

/// <summary>
/// Observable finite state machine phase of a <see cref="RefuelerUnit"/> (Flow 4.6, HS-8).
/// Behavior is dispatched polymorphically via <see cref="IRefuelerState"/> without manual switch statements.
/// </summary>
public enum RefuelerStateKind
{
    Idle = 1,
    Approaching = 2,
    Docking = 3,
    Transferring = 4,
    Cooldown = 5,
}
