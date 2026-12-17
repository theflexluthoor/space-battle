using System.Text.Json.Serialization;

using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Physics;

/// <summary>
/// Continuous linear trajectory of a circular hitbox over a single simulation tick t in [0, 1].
/// Reusable across ships, missiles, and external environment rules (e.g. meteorites) without inheritance.
/// </summary>
[JsonConverter(typeof(SweptCircleJsonConverter))]
public readonly record struct SweptCircle
{
    private SweptCircle(Vector2D startPosition, Vector2D endPosition, double radius)
    {
        StartPosition = startPosition;
        EndPosition = endPosition;
        Radius = radius;
    }

    public Vector2D StartPosition { get; }

    public Vector2D EndPosition { get; }

    public double Radius { get; }

    [JsonIgnore]
    public Vector2D Displacement => EndPosition - StartPosition;

    public static DomainResult<SweptCircle> Create(Vector2D startPosition, Vector2D endPosition, double radius)
    {
        if (!double.IsFinite(radius) || radius < 0.0)
        {
            return DomainResult.Failure<SweptCircle>(
                "SweptCircle.InvalidRadius",
                "Hitbox radius must be a finite non-negative number.");
        }

        return DomainResult.Success(new SweptCircle(startPosition, endPosition, radius));
    }

    public DomainResult<Vector2D> PositionAt(double time)
    {
        if (!double.IsFinite(time) || time < 0.0 || time > 1.0)
        {
            return DomainResult.Failure<Vector2D>(
                "SweptCircle.InvalidTime",
                "Normalized tick time must lie within [0, 1].");
        }

        Vector2D offset = Displacement.Multiply(time).Value;
        return DomainResult.Success(StartPosition.Add(offset));
    }
}
