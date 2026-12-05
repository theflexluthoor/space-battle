namespace SpaceBattle.BattleCore.Physics;

/// <summary>
/// Strategy interface for detecting collisions between circular bodies moving during a tick (Flow 3.5, HS-7).
/// </summary>
public interface ICollisionDetector
{
    CollisionResult Detect(SweptCircle first, SweptCircle second);
}
