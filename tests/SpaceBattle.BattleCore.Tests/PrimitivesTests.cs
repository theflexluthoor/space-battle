using System.Text.Json;
using System.Text.Json.Serialization;
using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Tests;

public sealed class PrimitivesTests
{
    private static readonly JsonSerializerOptions NamedFloatingPointOptions = new()
    {
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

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
        Assert.False(double.IsNegative(sum.Y));

        Vector2D diff = a - b;
        Assert.Equal(3.0, diff.X);
        Assert.Equal(8.0, diff.Y);

        Vector2D negated = -a;
        Assert.Equal(-3.0, negated.X);
        Assert.Equal(-4.0, negated.Y);
        Assert.False(double.IsNegative((-Vector2D.Zero).X));

        DomainResult<Vector2D> scaled = a.Multiply(2.5);
        Assert.True(scaled.IsSuccess);
        Assert.Equal(7.5, scaled.Value.X);
        Assert.Equal(10.0, scaled.Value.Y);

        Vector2D scaledZero = Vector2D.Create(-1.0, -2.0).Value.Multiply(0.0).Value;
        Assert.False(double.IsNegative(scaledZero.X));
        Assert.False(double.IsNegative(scaledZero.Y));

        Assert.Equal(-16.0, a.Dot(b));
        double zeroDot = Vector2D.Create(-1.0, -1.0).Value.Dot(Vector2D.Zero);
        Assert.Equal(0.0, zeroDot);
        Assert.False(double.IsNegative(zeroDot));

        Assert.Equal(73.0, a.DistanceSquaredTo(b));
        Assert.Equal(System.Math.Sqrt(73.0), a.DistanceTo(b), precision: 10);
        Assert.Equal("(3, 4)", a.ToString());

        Vector2D huge = Vector2D.Create(1e200, 0.0).Value;
        Vector2D tiny = Vector2D.Create(1e-200, 0.0).Value;
        Assert.Equal(1e200, huge.Length);
        Assert.Equal(1e-200, tiny.Length);
        Assert.Equal(1e200, huge.DistanceTo(Vector2D.Zero));
    }

    [Fact]
    public void Vector2D_ArithmeticOverflow_ShouldFailOrThrow()
    {
        Vector2D hugeX = Vector2D.Create(1e200, 0.0).Value;
        Vector2D hugeY = Vector2D.Create(0.0, 1e200).Value;
        Vector2D maxX = Vector2D.Create(double.MaxValue, 0.0).Value;
        Vector2D maxY = Vector2D.Create(0.0, double.MaxValue).Value;

        DomainResult<Vector2D> overflowX = hugeX.Multiply(1e200);
        Assert.True(overflowX.IsFailure);
        Assert.Equal("Vector2D.Overflow", overflowX.Error.Code);

        DomainResult<Vector2D> overflowY = hugeY.Multiply(1e200);
        Assert.True(overflowY.IsFailure);
        Assert.Equal("Vector2D.Overflow", overflowY.Error.Code);

        Assert.Throws<OverflowException>(() => _ = maxX + maxX);
        Assert.Throws<OverflowException>(() => _ = maxY + maxY);
        Assert.Throws<OverflowException>(() => _ = maxX - (-maxX));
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
    public void DiscreteAngle_RotateAndVelocity_ShouldHaveZeroDriftAndAvoidIntOverflow()
    {
        DiscreteAngle angle = DiscreteAngle.Create(0, DiscreteAngle.DefaultDirectionsNumber).Value;

        Assert.Equal(Vector2D.UnitX, angle.ToUnitVector());
        Assert.Equal(Vector2D.UnitY, angle.RotateBySteps(2).ToUnitVector());
        Assert.Equal(Vector2D.Create(-1.0, 0.0).Value, angle.RotateBySteps(4).ToUnitVector());
        Assert.Equal(Vector2D.Create(0.0, -1.0).Value, angle.RotateBySteps(-2).ToUnitVector());

        Vector2D zeroVelocityWest = angle.RotateBySteps(4).ToVelocityVector(0.0).Value;
        Assert.Equal(0.0, zeroVelocityWest.X);
        Assert.False(double.IsNegative(zeroVelocityWest.X));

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

        // Large step counts must not overflow 32-bit int on non-power-of-two N
        DiscreteAngle angle360 = DiscreteAngle.Create(1, 360).Value;
        Assert.Equal(128, angle360.RotateBySteps(int.MaxValue).Direction);
        Assert.Equal(128, angle360.Rotate(RotationDirection.CounterClockwise, int.MaxValue).Value.Direction);
        Assert.Equal(234, angle360.Rotate(RotationDirection.Clockwise, int.MaxValue).Value.Direction);
        Assert.Equal(233, angle360.RotateBySteps(int.MinValue).Direction);

        DiscreteAngle angle3 = DiscreteAngle.Create(2, 3).Value;
        Assert.Equal(0, angle3.RotateBySteps(int.MaxValue).Direction);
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

        DomainResult<Vector2D> negativeSpeed = valid.ToVelocityVector(-1.0);
        DomainResult<Vector2D> nanSpeed = valid.ToVelocityVector(double.NaN);
        DomainResult<Vector2D> infSpeed = valid.ToVelocityVector(double.PositiveInfinity);
        Assert.True(negativeSpeed.IsFailure);
        Assert.True(nanSpeed.IsFailure);
        Assert.True(infSpeed.IsFailure);
        Assert.Equal("DiscreteAngle.InvalidSpeed", negativeSpeed.Error.Code);
        Assert.Equal("DiscreteAngle.InvalidSpeed", nanSpeed.Error.Code);
        Assert.Equal("DiscreteAngle.InvalidSpeed", infSpeed.Error.Code);
    }

    [Fact]
    public void SectorBounds_CreateAndContainment_ShouldValidatePointsCirclesAndBoundaryPrecision()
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

        SectorBounds normalizedZero = SectorBounds.Create(-0.0, 10.0, -0.0, 10.0).Value;
        Assert.False(double.IsNegative(normalizedZero.MinX));
        Assert.False(double.IsNegative(normalizedZero.MinY));

        Assert.True(bounds.Contains(Vector2D.Create(0.0, 0.0).Value));
        Assert.True(bounds.Contains(Vector2D.Create(100.0, 80.0).Value));
        Assert.False(bounds.Contains(Vector2D.Create(-0.1, 10.0).Value));
        Assert.False(bounds.Contains(Vector2D.Create(100.1, 10.0).Value));
        Assert.False(bounds.Contains(Vector2D.Create(10.0, -0.1).Value));
        Assert.False(bounds.Contains(Vector2D.Create(10.0, 80.1).Value));

        Assert.True(bounds.ContainsCircle(Vector2D.Create(10.0, 10.0).Value, 10.0));
        Assert.True(bounds.ContainsCircle(Vector2D.Create(100.0, 40.0).Value, 0.0));
        Assert.False(bounds.ContainsCircle(Vector2D.Create(100.0, 40.0).Value, 1e-15));
        Assert.False(bounds.ContainsCircle(Vector2D.Create(9.0, 10.0).Value, 10.0));
        Assert.False(bounds.ContainsCircle(Vector2D.Create(91.0, 10.0).Value, 10.0));
        Assert.False(bounds.ContainsCircle(Vector2D.Create(10.0, 9.0).Value, 10.0));
        Assert.False(bounds.ContainsCircle(Vector2D.Create(10.0, 71.0).Value, 10.0));
        Assert.False(bounds.ContainsCircle(Vector2D.Create(50.0, 40.0).Value, -1.0));
        Assert.False(bounds.ContainsCircle(Vector2D.Create(50.0, 40.0).Value, double.NaN));
        Assert.False(bounds.ContainsCircle(Vector2D.Create(50.0, 40.0).Value, double.PositiveInfinity));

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
    [InlineData(-double.MaxValue, double.MaxValue, 0, 10, "SectorBounds.RangeOverflow")]
    [InlineData(0, 10, -double.MaxValue, double.MaxValue, "SectorBounds.RangeOverflow")]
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
    public void HitPointsAndDamageAbsorptionResult_ShouldEnforceInvariants()
    {
        HitPoints defaultPool = default;
        Assert.True(defaultPool.IsDepleted);
        Assert.True(defaultPool.IsFull);
        Assert.Equal(defaultPool, HitPoints.Create(0, 0).Value);

        HitPoints full = HitPoints.Full(100).Value;
        Assert.Equal(100, full.Current);
        Assert.Equal(100, full.Maximum);
        Assert.True(full.IsFull);
        Assert.False(full.IsDepleted);

        DamageAbsorptionResult zeroDamage = full.ApplyDamage(0).Value;
        Assert.Equal(full, zeroDamage.Remaining);
        Assert.Equal(0, zeroDamage.Absorbed);
        Assert.Equal(0, zeroDamage.Overflow);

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

        DamageAbsorptionResult maxDamage = full.ApplyDamage(int.MaxValue).Value;
        Assert.Equal(100, maxDamage.Absorbed);
        Assert.Equal(int.MaxValue - 100, maxDamage.Overflow);

        Assert.Equal(40, overflow.Remaining.Restore(40).Value.Current);
        Assert.Equal(0, overflow.Remaining.Restore(0).Value.Current);

        HitPoints restoredClamped = overflow.Remaining.Restore(40).Value.Restore(int.MaxValue).Value;
        Assert.Equal(100, restoredClamped.Current);
        Assert.True(restoredClamped.IsFull);

        DomainResult<HitPoints> negMax = HitPoints.Create(0, -1);
        DomainResult<HitPoints> negCurrent = HitPoints.Create(-1, 10);
        DomainResult<HitPoints> exceedsMax = HitPoints.Create(11, 10);
        DomainResult<DamageAbsorptionResult> negDmg = full.ApplyDamage(-5);
        DomainResult<HitPoints> negRestore = full.Restore(-5);

        Assert.True(negMax.IsFailure);
        Assert.True(negCurrent.IsFailure);
        Assert.True(exceedsMax.IsFailure);
        Assert.True(negDmg.IsFailure);
        Assert.True(negRestore.IsFailure);
        Assert.Equal("HitPoints.NegativeMaximum", negMax.Error.Code);
        Assert.Equal("HitPoints.NegativeCurrent", negCurrent.Error.Code);
        Assert.Equal("HitPoints.CurrentExceedsMaximum", exceedsMax.Error.Code);
        Assert.Equal("HitPoints.NegativeDamage", negDmg.Error.Code);
        Assert.Equal("HitPoints.NegativeRestore", negRestore.Error.Code);

        DomainResult<DamageAbsorptionResult> validAbsorption = DamageAbsorptionResult.Create(HitPoints.Create(0, 100).Value, 100, 25);
        Assert.True(validAbsorption.IsSuccess);
        Assert.Equal(25, validAbsorption.Value.Overflow);

        DomainResult<DamageAbsorptionResult> negAbsorbed = DamageAbsorptionResult.Create(full, -1, 0);
        DomainResult<DamageAbsorptionResult> negOverflow = DamageAbsorptionResult.Create(full, 0, -1);
        DomainResult<DamageAbsorptionResult> invalidOverflow = DamageAbsorptionResult.Create(full, 0, 10);

        Assert.True(negAbsorbed.IsFailure);
        Assert.True(negOverflow.IsFailure);
        Assert.True(invalidOverflow.IsFailure);
        Assert.Equal("DamageAbsorptionResult.NegativeAbsorbed", negAbsorbed.Error.Code);
        Assert.Equal("DamageAbsorptionResult.NegativeOverflow", negOverflow.Error.Code);
        Assert.Equal("DamageAbsorptionResult.OverflowWithRemainingPool", invalidOverflow.Error.Code);
    }

    [Fact]
    public void Primitives_JsonRoundTrip_ShouldPreserveValuesAndOmitComputedProperties()
    {
        Vector2D vector = Vector2D.Create(1e200, -4.5).Value;
        string vectorJson = JsonSerializer.Serialize(vector);
        Assert.DoesNotContain("Length", vectorJson, StringComparison.Ordinal);
        Assert.Equal(vector, JsonSerializer.Deserialize<Vector2D>(vectorJson));

        DiscreteAngle angle = DiscreteAngle.Create(3, 8).Value;
        string angleJson = JsonSerializer.Serialize(angle);
        Assert.DoesNotContain("Radians", angleJson, StringComparison.Ordinal);
        Assert.DoesNotContain("Degrees", angleJson, StringComparison.Ordinal);
        Assert.DoesNotContain("IsInitialized", angleJson, StringComparison.Ordinal);
        Assert.Equal(angle, JsonSerializer.Deserialize<DiscreteAngle>(angleJson));

        SectorBounds bounds = SectorBounds.Create(-50.0, 100.0, -20.0, 80.0).Value;
        string boundsJson = JsonSerializer.Serialize(bounds);
        Assert.DoesNotContain("Width", boundsJson, StringComparison.Ordinal);
        Assert.DoesNotContain("Height", boundsJson, StringComparison.Ordinal);
        Assert.DoesNotContain("IsInitialized", boundsJson, StringComparison.Ordinal);
        Assert.Equal(bounds, JsonSerializer.Deserialize<SectorBounds>(boundsJson));

        HitPoints hp = HitPoints.Create(40, 100).Value;
        string hpJson = JsonSerializer.Serialize(hp);
        Assert.DoesNotContain("IsDepleted", hpJson, StringComparison.Ordinal);
        Assert.DoesNotContain("IsFull", hpJson, StringComparison.Ordinal);
        Assert.Equal(hp, JsonSerializer.Deserialize<HitPoints>(hpJson));

        DamageAbsorptionResult absorption = hp.ApplyDamage(65).Value;
        string absorptionJson = JsonSerializer.Serialize(absorption);
        Assert.Equal(absorption, JsonSerializer.Deserialize<DamageAbsorptionResult>(absorptionJson));
    }

    [Fact]
    public void Primitives_InvalidOrUninitializedJson_ShouldThrowJsonException()
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Vector2D>("{}"));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Vector2D>("""{"X":"NaN","Y":0}""", NamedFloatingPointOptions));

        Assert.Throws<JsonException>(() => JsonSerializer.Serialize(default(DiscreteAngle)));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<DiscreteAngle>("{}"));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<DiscreteAngle>("""{"Direction":0,"DirectionsNumber":1}"""));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<DiscreteAngle>("""{"Direction":-1,"DirectionsNumber":8}"""));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<DiscreteAngle>("""{"Direction":8,"DirectionsNumber":8}"""));

        Assert.Throws<JsonException>(() => JsonSerializer.Serialize(default(SectorBounds)));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<SectorBounds>("{}"));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<SectorBounds>("""{"MinX":10,"MaxX":5,"MinY":0,"MaxY":10}"""));

        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<HitPoints>("{}"));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<HitPoints>("""{"Current":200,"Maximum":100}"""));

        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<DamageAbsorptionResult>("{}"));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<DamageAbsorptionResult>(
            """{"Remaining":{"Current":50,"Maximum":100},"Absorbed":10,"Overflow":5}"""));
    }
}
