using System.Text.Json.Serialization;

using SpaceBattle.BattleCore.Primitives;

namespace SpaceBattle.BattleCore.Physics;

/// <summary>
/// Immutable result of continuous collision detection between two swept circles on t in [0, 1].
/// </summary>
[JsonConverter(typeof(CollisionResultJsonConverter))]
public readonly record struct CollisionResult
{
    public static readonly CollisionResult None = new(hasCollided: false, timeOfImpact: 0.0, contactPoint: Vector2D.Zero);

    private CollisionResult(bool hasCollided, double timeOfImpact, Vector2D contactPoint)
    {
        HasCollided = hasCollided;
        TimeOfImpact = timeOfImpact;
        ContactPoint = contactPoint;
    }

    public bool HasCollided { get; }

    public double TimeOfImpact { get; }

    public Vector2D ContactPoint { get; }

    public static CollisionResult Hit(double timeOfImpact, Vector2D contactPoint)
    {
        if (!double.IsFinite(timeOfImpact) || timeOfImpact < 0.0 || timeOfImpact > 1.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(timeOfImpact),
                timeOfImpact,
                "TimeOfImpact must be a finite number within [0, 1].");
        }

        return new CollisionResult(hasCollided: true, timeOfImpact, contactPoint);
    }
}
