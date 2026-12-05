using SpaceBattle.BattleCore.Primitives;

namespace SpaceBattle.BattleCore.Physics;

/// <summary>
/// Analytical Continuous Collision Detection (CCD) for swept circles on t in [0, 1].
/// Eliminates high-speed projectile tunneling (Hot Spot HS-7) without sub-stepping drift.
/// </summary>
public sealed class ContinuousCollisionDetector : ICollisionDetector
{
    private const double Epsilon = 1e-12;

    public CollisionResult Detect(SweptCircle first, SweptCircle second)
    {
        Vector2D relativeStart = first.StartPosition - second.StartPosition;
        Vector2D relativeDisplacement = first.Displacement - second.Displacement;
        double combinedRadius = first.Radius + second.Radius;
        double combinedRadiusSquared = combinedRadius * combinedRadius;

        double c = relativeStart.LengthSquared - combinedRadiusSquared;
        if (c <= 0.0)
        {
            Vector2D contactAtZero = ComputeContactPoint(first.StartPosition, first.Radius, second.StartPosition, second.Radius);
            return CollisionResult.Hit(0.0, contactAtZero);
        }

        double a = relativeDisplacement.LengthSquared;
        if (a <= Epsilon)
        {
            return CollisionResult.None;
        }

        double halfB = relativeStart.Dot(relativeDisplacement);
        if (halfB >= 0.0)
        {
            return CollisionResult.None;
        }

        double discriminant = (halfB * halfB) - (a * c);
        if (discriminant < 0.0)
        {
            return CollisionResult.None;
        }

        double sqrtDiscriminant = Math.Sqrt(discriminant);
        double timeOfImpact = (-halfB - sqrtDiscriminant) / a;
        if (timeOfImpact > 1.0)
        {
            return CollisionResult.None;
        }

        double clampedTime = Math.Max(0.0, timeOfImpact);
        Vector2D firstAtHit = first.PositionAt(clampedTime).Value;
        Vector2D secondAtHit = second.PositionAt(clampedTime).Value;
        Vector2D contact = ComputeContactPoint(firstAtHit, first.Radius, secondAtHit, second.Radius);

        return CollisionResult.Hit(clampedTime, contact);
    }

    private static Vector2D ComputeContactPoint(
        Vector2D firstCenter,
        double firstRadius,
        Vector2D secondCenter,
        double secondRadius)
    {
        double combinedRadius = firstRadius + secondRadius;
        if (combinedRadius <= Epsilon)
        {
            return firstCenter;
        }

        double weight = firstRadius / combinedRadius;
        Vector2D offset = (secondCenter - firstCenter).Multiply(weight).Value;
        return firstCenter.Add(offset);
    }
}
