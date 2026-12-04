using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Tests;

public sealed class PrimitivesTests
{
    [Fact]
    public void Vector2D_CreateAndArithmetic_ShouldComputeExpectedValues()
    {
        Vector2D a = Vector2D.Create(3.0, 4.0).Value;
        Vector2D b = Vector2D.Create(-0.0, -4.0).Value;

        Assert.Equal(0.0, Vector2D.Zero.X);
        Assert.Equal(0.0, Vector2D.Zero.Y);
        Assert.Equal(1.0, Vector2D.UnitX.X);
        Assert.Equal(1.0, Vector2D.UnitY.Y);
        Assert.Equal(25.0, a.LengthSquared);
        Assert.Equal(5.0, a.Length, precision: 10);
        Assert.Equal(0.0, b.X);
        Assert.False(double.IsNegative(b.X));

        Vector2D sum = a + b;
        Assert.Equal(3.0, sum.X);
        Assert.Equal(0.0, sum.Y);

        Vector2D diff = a - b;
        Assert.Equal(3.0, diff.X);
        Assert.Equal(8.0, diff.Y);

        Vector2D negated = -a;
        Assert.Equal(-3.0, negated.X);
        Assert.Equal(-4.0, negated.Y);

        DomainResult<Vector2D> scaled = a.Multiply(2.5);
        Assert.True(scaled.IsSuccess);
        Assert.Equal(7.5, scaled.Value.X);
        Assert.Equal(10.0, scaled.Value.Y);

        Assert.Equal(-16.0, a.Dot(b));
        Assert.Equal(73.0, a.DistanceSquaredTo(b));
        Assert.Equal(System.Math.Sqrt(73.0), a.DistanceTo(b), precision: 10);
        Assert.Equal("(3, 4)", a.ToString());
    }

    [Theory]
    [InlineData(double.NaN, 1.0, "Vector2D.InvalidX")]
    [InlineData(double.PositiveInfinity, 1.0, "Vector2D.InvalidX")]
    [InlineData(1.0, double.NaN, "Vector2D.InvalidY")]
    [InlineData(1.0, double.NegativeInfinity, "Vector2D.InvalidY")]
    public void Vector2D_CreateWithNonFiniteCoordinates_ShouldFail(double x, double y, string expectedCode)
    {
        DomainResult<Vector2D> result = Vector2D.Create(x, y);

        Assert.True(result.IsFailure);
        Assert.Equal(expectedCode, result.Error.Code);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void Vector2D_MultiplyWithNonFiniteScalar_ShouldFail(double scalar)
    {
        DomainResult<Vector2D> result = Vector2D.UnitX.Multiply(scalar);

        Assert.True(result.IsFailure);
        Assert.Equal("Vector2D.InvalidScalar", result.Error.Code);
    }

    [Theory]
    [InlineData(0, 8, 0, 0.0)]
    [InlineData(8, 8, 0, 0.0)]
    [InlineData(10, 8, 2, 90.0)]
    [InlineData(-1, 8, 7, 315.0)]
    [InlineData(-9, 8, 7, 315.0)]
    [InlineData(3, 4, 3, 270.0)]
    public void DiscreteAngle_Create_ShouldNormalizeDirectionModuloN(
        int rawDirection,
        int directionsNumber,
        int expectedDirection,
        double expectedDegrees)
    {
        DomainResult<DiscreteAngle> result = DiscreteAngle.Create(rawDirection, directionsNumber);

        Assert.True(result.IsSuccess);
        Assert.True(result.Value.IsInitialized);
        Assert.Equal(expectedDirection, result.Value.Direction);
        Assert.Equal(directionsNumber, result.Value.DirectionsNumber);
        Assert.Equal(expectedDegrees, result.Value.Degrees, precision: 10);
        Assert.Equal(expectedDegrees * System.Math.PI / 180.0, result.Value.Radians, precision: 10);
        Assert.Equal($"{expectedDirection}/{directionsNumber}", result.Value.ToString());
    }

    [Theory]
    [InlineData(-5)]
    [InlineData(0)]
    [InlineData(1)]
    public void DiscreteAngle_CreateWithTooFewDirections_ShouldFail(int directionsNumber)
    {
        DomainResult<DiscreteAngle> result = DiscreteAngle.Create(0, directionsNumber);

        Assert.True(result.IsFailure);
        Assert.Equal("DiscreteAngle.InvalidDirectionsNumber", result.Error.Code);
    }

    [Fact]
    public void DiscreteAngle_RotateAndVelocity_ShouldHaveZeroDriftAcrossTenThousandRotations()
    {
        DiscreteAngle angle = DiscreteAngle.Create(0, DiscreteAngle.DefaultDirectionsNumber).Value;

        Assert.Equal(Vector2D.UnitX, angle.ToUnitVector());
        Assert.Equal(Vector2D.UnitY, angle.RotateBySteps(2).ToUnitVector());
        Assert.Equal(Vector2D.Create(-1.0, 0.0).Value, angle.RotateBySteps(4).ToUnitVector());
        Assert.Equal(Vector2D.Create(0.0, -1.0).Value, angle.RotateBySteps(-2).ToUnitVector());

        Vector2D diagonal = angle.RotateBySteps(1).ToUnitVector();
        Assert.Equal(System.Math.Sqrt(0.5), diagonal.X, precision: 12);
        Assert.Equal(System.Math.Sqrt(0.5), diagonal.Y, precision: 12);

        // 10,000 CCW rotations (1,250 full revolutions) must produce exact original heading and speed
        DiscreteAngle current = angle;
        for (int i = 0; i < 10_000; i++)
        {
            current = current.Rotate(RotationDirection.CounterClockwise).Value;
        }

        Assert.Equal(0, current.Direction);
        DomainResult<Vector2D> velocity = current.ToVelocityVector(5.0);
        Assert.True(velocity.IsSuccess);
        Assert.Equal(5.0, velocity.Value.X, precision: 12);
        Assert.Equal(0.0, velocity.Value.Y, precision: 12);

        DiscreteAngle turnedCw = current.Rotate(RotationDirection.Clockwise, 3).Value;
        Assert.Equal(5, turnedCw.Direction);
    }

    [Fact]
    public void DiscreteAngle_InvalidRotationAndSpeedAndUninitialized_ShouldFailOrThrow()
    {
        DiscreteAngle uninitialized = default;
        Assert.False(uninitialized.IsInitialized);
        Assert.Throws<InvalidOperationException>(() => _ = uninitialized.Radians);
        Assert.Throws<InvalidOperationException>(() => _ = uninitialized.Degrees);
        Assert.Throws<InvalidOperationException>(() => _ = uninitialized.RotateBySteps(1));
        Assert.Throws<InvalidOperationException>(() => _ = uninitialized.ToUnitVector());

        DomainResult<DiscreteAngle> uninitRotate = uninitialized.Rotate(RotationDirection.Clockwise);
        Assert.True(uninitRotate.IsFailure);
        Assert.Equal("DiscreteAngle.Uninitialized", uninitRotate.Error.Code);

        DomainResult<Vector2D> uninitVelocity = uninitialized.ToVelocityVector(5.0);
        Assert.True(uninitVelocity.IsFailure);
        Assert.Equal("DiscreteAngle.Uninitialized", uninitVelocity.Error.Code);

        DiscreteAngle valid = DiscreteAngle.Create(1).Value;

        DomainResult<DiscreteAngle> zeroSteps = valid.Rotate(RotationDirection.Clockwise, 0);
        Assert.True(zeroSteps.IsFailure);
        Assert.Equal("DiscreteAngle.InvalidSteps", zeroSteps.Error.Code);

        DomainResult<DiscreteAngle> invalidDir = valid.Rotate((RotationDirection)99, 1);
        Assert.True(invalidDir.IsFailure);
        Assert.Equal("DiscreteAngle.InvalidDirection", invalidDir.Error.Code);

        Assert.Equal("DiscreteAngle.InvalidSpeed", valid.ToVelocityVector(-1.0).Error!.Code);
        Assert.Equal("DiscreteAngle.InvalidSpeed", valid.ToVelocityVector(double.NaN).Error!.Code);
        Assert.Equal("DiscreteAngle.InvalidSpeed", valid.ToVelocityVector(double.PositiveInfinity).Error!.Code);
    }

    [Fact]
    public void SectorBounds_CreateAndContainment_ShouldValidatePointsAndCircles()
    {
        DomainResult<SectorBounds> fromSize = SectorBounds.CreateFromSize(100.0, 80.0);
        Assert.True(fromSize.IsSuccess);
        SectorBounds bounds = fromSize.Value;

        Assert.True(bounds.IsInitialized);
        Assert.Equal(0.0, bounds.MinX);
        Assert.Equal(100.0, bounds.MaxX);
        Assert.Equal(0.0, bounds.MinY);
        Assert.Equal(80.0, bounds.MaxY);
        Assert.Equal(100.0, bounds.Width);
        Assert.Equal(80.0, bounds.Height);

        Assert.True(bounds.Contains(Vector2D.Create(0.0, 0.0).Value));
        Assert.True(bounds.Contains(Vector2D.Create(100.0, 80.0).Value));
        Assert.False(bounds.Contains(Vector2D.Create(-0.1, 10.0).Value));
        Assert.False(bounds.Contains(Vector2D.Create(100.1, 10.0).Value));
        Assert.False(bounds.Contains(Vector2D.Create(10.0, -0.1).Value));
        Assert.False(bounds.Contains(Vector2D.Create(10.0, 80.1).Value));

        Assert.True(bounds.ContainsCircle(Vector2D.Create(10.0, 10.0).Value, 10.0));
        Assert.False(bounds.ContainsCircle(Vector2D.Create(9.0, 10.0).Value, 10.0));
        Assert.False(bounds.ContainsCircle(Vector2D.Create(91.0, 10.0).Value, 10.0));
        Assert.False(bounds.ContainsCircle(Vector2D.Create(10.0, 9.0).Value, 10.0));
        Assert.False(bounds.ContainsCircle(Vector2D.Create(10.0, 71.0).Value, 10.0));
        Assert.False(bounds.ContainsCircle(Vector2D.Create(50.0, 40.0).Value, -1.0));
        Assert.False(bounds.ContainsCircle(Vector2D.Create(50.0, 40.0).Value, double.NaN));

        SectorBounds uninitialized = default;
        Assert.False(uninitialized.IsInitialized);
        Assert.False(uninitialized.Contains(Vector2D.Zero));
        Assert.False(uninitialized.ContainsCircle(Vector2D.Zero, 1.0));
    }

    [Theory]
    [InlineData(double.NaN, 10, 0, 10, "SectorBounds.NonFiniteCoordinates")]
    [InlineData(0, double.PositiveInfinity, 0, 10, "SectorBounds.NonFiniteCoordinates")]
    [InlineData(0, 10, double.NegativeInfinity, 10, "SectorBounds.NonFiniteCoordinates")]
    [InlineData(0, 10, 0, double.NaN, "SectorBounds.NonFiniteCoordinates")]
    [InlineData(10, 10, 0, 10, "SectorBounds.InvalidHorizontalRange")]
    [InlineData(15, 10, 0, 10, "SectorBounds.InvalidHorizontalRange")]
    [InlineData(0, 10, 10, 10, "SectorBounds.InvalidVerticalRange")]
    [InlineData(0, 10, 20, 10, "SectorBounds.InvalidVerticalRange")]
    public void SectorBounds_CreateWithInvalidValues_ShouldFail(
        double minX,
        double maxX,
        double minY,
        double maxY,
        string expectedCode)
    {
        DomainResult<SectorBounds> result = SectorBounds.Create(minX, maxX, minY, maxY);

        Assert.True(result.IsFailure);
        Assert.Equal(expectedCode, result.Error.Code);
    }

    [Fact]
    public void HitPoints_CreateDamageAndRestore_ShouldEnforceInvariants()
    {
        HitPoints full = HitPoints.Full(100).Value;
        Assert.Equal(100, full.Current);
        Assert.Equal(100, full.Maximum);
        Assert.True(full.IsFull);
        Assert.False(full.IsDepleted);

        DamageAbsorptionResult partial = full.ApplyDamage(35).Value;
        Assert.Equal(65, partial.Remaining.Current);
        Assert.Equal(35, partial.Absorbed);
        Assert.Equal(0, partial.Overflow);
        Assert.False(partial.Remaining.IsFull);

        DamageAbsorptionResult overflow = partial.Remaining.ApplyDamage(100).Value;
        Assert.Equal(0, overflow.Remaining.Current);
        Assert.True(overflow.Remaining.IsDepleted);
        Assert.Equal(65, overflow.Absorbed);
        Assert.Equal(35, overflow.Overflow);

        HitPoints restoredPartial = overflow.Remaining.Restore(40).Value;
        Assert.Equal(40, restoredPartial.Current);

        HitPoints restoredClamped = restoredPartial.Restore(int.MaxValue).Value;
        Assert.Equal(100, restoredClamped.Current);
        Assert.True(restoredClamped.IsFull);

        Assert.Equal("HitPoints.NegativeMaximum", HitPoints.Create(0, -1).Error!.Code);
        Assert.Equal("HitPoints.NegativeCurrent", HitPoints.Create(-1, 10).Error!.Code);
        Assert.Equal("HitPoints.CurrentExceedsMaximum", HitPoints.Create(11, 10).Error!.Code);
        Assert.Equal("HitPoints.NegativeDamage", full.ApplyDamage(-5).Error!.Code);
        Assert.Equal("HitPoints.NegativeRestore", full.Restore(-5).Error!.Code);
    }
}
