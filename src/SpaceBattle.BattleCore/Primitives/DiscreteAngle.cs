using System.Globalization;
using System.Text.Json.Serialization;

using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Primitives;

/// <summary>
/// Immutable discrete heading represented as a rational fraction Direction / DirectionsNumber in Z_N.
/// Eliminates accumulated floating-point rounding drift across arbitrary rotations.
/// </summary>
[JsonConverter(typeof(DiscreteAngleJsonConverter))]
public readonly record struct DiscreteAngle
{
    public const int DefaultDirectionsNumber = 8;

    private const double ZeroSnapEpsilon = 1e-12;

    private DiscreteAngle(int direction, int directionsNumber)
    {
        Direction = direction;
        DirectionsNumber = directionsNumber;
    }

    public int Direction { get; }

    public int DirectionsNumber { get; }

    [JsonIgnore]
    public bool IsInitialized => DirectionsNumber >= 2;

    [JsonIgnore]
    public double Radians => IsInitialized
        ? (2.0 * System.Math.PI * Direction) / DirectionsNumber
        : throw new InvalidOperationException("DiscreteAngle is not initialized.");

    [JsonIgnore]
    public double Degrees => IsInitialized
        ? (360.0 * Direction) / DirectionsNumber
        : throw new InvalidOperationException("DiscreteAngle is not initialized.");

    public static DomainResult<DiscreteAngle> Create(int direction, int directionsNumber = DefaultDirectionsNumber)
    {
        if (directionsNumber < 2)
        {
            return DomainResult.Failure<DiscreteAngle>(
                "DiscreteAngle.InvalidDirectionsNumber",
                "DirectionsNumber must be at least 2.");
        }

        int normalizedDirection = Normalize(direction, directionsNumber);
        return DomainResult.Success(new DiscreteAngle(normalizedDirection, directionsNumber));
    }

    public DiscreteAngle RotateBySteps(int steps)
    {
        EnsureInitialized();
        return new DiscreteAngle(Normalize((long)Direction + steps, DirectionsNumber), DirectionsNumber);
    }

    public DomainResult<DiscreteAngle> Rotate(RotationDirection direction, int steps = 1)
    {
        if (!IsInitialized)
        {
            return DomainResult.Failure<DiscreteAngle>(
                "DiscreteAngle.Uninitialized",
                "Cannot rotate an uninitialized discrete angle.");
        }

        if (steps <= 0)
        {
            return DomainResult.Failure<DiscreteAngle>(
                "DiscreteAngle.InvalidSteps",
                "Rotation steps must be a positive integer.");
        }

        if (direction is not (RotationDirection.Clockwise or RotationDirection.CounterClockwise))
        {
            return DomainResult.Failure<DiscreteAngle>(
                "DiscreteAngle.InvalidDirection",
                "Rotation direction must be Clockwise or CounterClockwise.");
        }

        long signedDelta = (long)(int)direction * steps;
        return DomainResult.Success(new DiscreteAngle(Normalize((long)Direction + signedDelta, DirectionsNumber), DirectionsNumber));
    }

    public Vector2D ToUnitVector()
    {
        EnsureInitialized();
        (double sin, double cos) = System.Math.SinCos(Radians);
        double x = SnapNearZero(cos);
        double y = SnapNearZero(sin);
        return Vector2D.Create(x, y).Value;
    }

    public DomainResult<Vector2D> ToVelocityVector(double speed)
    {
        if (!IsInitialized)
        {
            return DomainResult.Failure<Vector2D>(
                "DiscreteAngle.Uninitialized",
                "Cannot compute velocity for an uninitialized discrete angle.");
        }

        if (!double.IsFinite(speed) || speed < 0.0)
        {
            return DomainResult.Failure<Vector2D>(
                "DiscreteAngle.InvalidSpeed",
                "Speed must be a finite non-negative number.");
        }

        return ToUnitVector().Multiply(speed);
    }

    public override string ToString()
    {
        return string.Format(CultureInfo.InvariantCulture, "{0}/{1}", Direction, DirectionsNumber);
    }

    private void EnsureInitialized()
    {
        if (!IsInitialized)
        {
            throw new InvalidOperationException("DiscreteAngle is not initialized.");
        }
    }

    private static int Normalize(long direction, int directionsNumber)
    {
        long remainder = direction % directionsNumber;
        return (int)(remainder < 0 ? remainder + directionsNumber : remainder);
    }

    private static double SnapNearZero(double value)
    {
        return System.Math.Abs(value) < ZeroSnapEpsilon ? 0.0 : value;
    }
}
