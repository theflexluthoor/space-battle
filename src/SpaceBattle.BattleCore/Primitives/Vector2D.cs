using System.Globalization;
using System.Text.Json.Serialization;

using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Primitives;

/// <summary>
/// Immutable 2D Cartesian vector used for positions, displacements, and velocities.
/// </summary>
[JsonConverter(typeof(Vector2DJsonConverter))]
public readonly record struct Vector2D
{
    public static readonly Vector2D Zero = new(0.0, 0.0);

    public static readonly Vector2D UnitX = new(1.0, 0.0);

    public static readonly Vector2D UnitY = new(0.0, 1.0);

    private Vector2D(double x, double y)
    {
        X = x;
        Y = y;
    }

    public double X { get; }

    public double Y { get; }

    [JsonIgnore]
    public double LengthSquared => (X * X) + (Y * Y);

    [JsonIgnore]
    public double Length => double.Hypot(X, Y);

    public static DomainResult<Vector2D> Create(double x, double y)
    {
        if (!double.IsFinite(x))
        {
            return DomainResult.Failure<Vector2D>("Vector2D.InvalidX", "X coordinate must be a finite number.");
        }

        if (!double.IsFinite(y))
        {
            return DomainResult.Failure<Vector2D>("Vector2D.InvalidY", "Y coordinate must be a finite number.");
        }

        return DomainResult.Success(new Vector2D(NormalizeZero(x), NormalizeZero(y)));
    }

    public Vector2D Add(Vector2D other)
    {
        return CreateFiniteOrThrow(X + other.X, Y + other.Y);
    }

    public Vector2D Subtract(Vector2D other)
    {
        return CreateFiniteOrThrow(X - other.X, Y - other.Y);
    }

    public Vector2D Negate()
    {
        return new Vector2D(NormalizeZero(-X), NormalizeZero(-Y));
    }

    public DomainResult<Vector2D> Multiply(double scalar)
    {
        if (!double.IsFinite(scalar))
        {
            return DomainResult.Failure<Vector2D>("Vector2D.InvalidScalar", "Scale factor must be a finite number.");
        }

        double x = X * scalar;
        double y = Y * scalar;
        if (!double.IsFinite(x) || !double.IsFinite(y))
        {
            return DomainResult.Failure<Vector2D>(
                "Vector2D.Overflow",
                "Scaled vector coordinates overflow finite double range.");
        }

        return DomainResult.Success(new Vector2D(NormalizeZero(x), NormalizeZero(y)));
    }

    public double Dot(Vector2D other)
    {
        return NormalizeZero((X * other.X) + (Y * other.Y));
    }

    public double DistanceSquaredTo(Vector2D other)
    {
        double dx = X - other.X;
        double dy = Y - other.Y;
        return (dx * dx) + (dy * dy);
    }

    public double DistanceTo(Vector2D other)
    {
        return double.Hypot(X - other.X, Y - other.Y);
    }

    public static Vector2D operator +(Vector2D left, Vector2D right)
    {
        return left.Add(right);
    }

    public static Vector2D operator -(Vector2D left, Vector2D right)
    {
        return left.Subtract(right);
    }

    public static Vector2D operator -(Vector2D value)
    {
        return value.Negate();
    }

    public override string ToString()
    {
        return string.Format(CultureInfo.InvariantCulture, "({0}, {1})", X, Y);
    }

    private static Vector2D CreateFiniteOrThrow(double x, double y)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y))
        {
            throw new OverflowException("Vector arithmetic overflowed finite double range.");
        }

        return new Vector2D(NormalizeZero(x), NormalizeZero(y));
    }

    private static double NormalizeZero(double value)
    {
        return value == 0.0 ? 0.0 : value;
    }
}
