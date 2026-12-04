namespace SpaceBattle.BattleCore.Primitives;

/// <summary>
/// Discrete rotation direction in standard 2D Cartesian coordinates (X right, Y up).
/// </summary>
public enum RotationDirection
{
    /// <summary>
    /// Decreases the discrete heading sector index modulo N.
    /// </summary>
    Clockwise = -1,

    /// <summary>
    /// Increases the discrete heading sector index modulo N.
    /// </summary>
    CounterClockwise = 1,
}
