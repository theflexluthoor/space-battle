namespace SpaceBattle.Rules.Meteorites;

/// <summary>
/// Reason why an active meteorite was removed from the active battle sector.
/// </summary>
public enum MeteoriteDeactivationReason
{
    OutOfBounds = 1,
    ImpactedShip = 2,
    InterceptedMissile = 3,
}
