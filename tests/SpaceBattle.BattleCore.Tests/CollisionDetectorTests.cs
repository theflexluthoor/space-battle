using System.Text.Json;
using System.Text.Json.Serialization;

using SpaceBattle.BattleCore.Physics;
using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Tests;

public sealed class CollisionDetectorTests
{
    private readonly ContinuousCollisionDetector _detector = new();

    [Fact]
    public void SweptCircle_CreateAndPositionAt_ShouldValidateRadiusAndNormalizedTime()
    {
        Vector2D start = Vector2D.Create(0.0, 0.0).Value;
        Vector2D end = Vector2D.Create(10.0, 20.0).Value;

        Assert.True(SweptCircle.Create(start, end, -1.0).IsFailure);
        Assert.True(SweptCircle.Create(start, end, double.NaN).IsFailure);
        Assert.True(SweptCircle.Create(start, end, double.PositiveInfinity).IsFailure);

        DomainResult<SweptCircle> created = SweptCircle.Create(start, end, 2.5);
        Assert.True(created.IsSuccess);
        SweptCircle circle = created.Value;

        Assert.Equal(Vector2D.Create(10.0, 20.0).Value, circle.Displacement);
        Assert.Equal(Vector2D.Create(5.0, 10.0).Value, circle.PositionAt(0.5).Value);
        Assert.True(circle.PositionAt(-0.1).IsFailure);
        Assert.True(circle.PositionAt(1.1).IsFailure);
        Assert.True(circle.PositionAt(double.NaN).IsFailure);
    }

    [Fact]
    public void CollisionResult_HitWithOutOfRangeTime_ShouldThrowArgumentOutOfRangeException()
    {
        Assert.False(CollisionResult.None.HasCollided);
        Assert.Equal(0.0, CollisionResult.None.TimeOfImpact);
        Assert.Equal(Vector2D.Zero, CollisionResult.None.ContactPoint);

        Assert.Throws<ArgumentOutOfRangeException>(() => CollisionResult.Hit(-0.01, Vector2D.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(() => CollisionResult.Hit(1.01, Vector2D.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(() => CollisionResult.Hit(double.NaN, Vector2D.Zero));
    }

    [Fact]
    public void Detect_HighSpeedMissilePassingThroughShipInSingleTick_ShouldPreventTunneling_HS7()
    {
        // V = 1000 >> 2 * R = 5: discrete endpoint check would completely miss the ship at x = 500
        SweptCircle missile = SweptCircle.Create(
            Vector2D.Create(0.0, 0.0).Value,
            Vector2D.Create(1000.0, 0.0).Value,
            radius: 0.5).Value;

        SweptCircle ship = SweptCircle.Create(
            Vector2D.Create(500.0, 0.0).Value,
            Vector2D.Create(500.0, 0.0).Value,
            radius: 2.0).Value;

        CollisionResult result = _detector.Detect(missile, ship);

        Assert.True(result.HasCollided);
        Assert.InRange(result.TimeOfImpact, 0.497, 0.498);
        Assert.InRange(result.ContactPoint.X, 497.9, 498.1);
        Assert.Equal(0.0, result.ContactPoint.Y, precision: 6);
    }

    [Fact]
    public void Detect_TwoMovingBodiesConverging_ShouldComputeExactTimeAndContactPoint()
    {
        SweptCircle first = SweptCircle.Create(
            Vector2D.Create(0.0, 0.0).Value,
            Vector2D.Create(10.0, 0.0).Value,
            radius: 1.0).Value;

        SweptCircle second = SweptCircle.Create(
            Vector2D.Create(10.0, 0.0).Value,
            Vector2D.Create(0.0, 0.0).Value,
            radius: 1.0).Value;

        CollisionResult result = _detector.Detect(first, second);

        Assert.True(result.HasCollided);
        Assert.Equal(0.4, result.TimeOfImpact, precision: 6);
        Assert.Equal(5.0, result.ContactPoint.X, precision: 6);
        Assert.Equal(0.0, result.ContactPoint.Y, precision: 6);
    }

    [Fact]
    public void Detect_GrazingTangentTrajectory_ShouldReportCollision()
    {
        SweptCircle missile = SweptCircle.Create(
            Vector2D.Create(0.0, 2.0).Value,
            Vector2D.Create(10.0, 2.0).Value,
            radius: 1.0).Value;

        SweptCircle ship = SweptCircle.Create(
            Vector2D.Create(5.0, 0.0).Value,
            Vector2D.Create(5.0, 0.0).Value,
            radius: 1.0).Value;

        CollisionResult result = _detector.Detect(missile, ship);

        Assert.True(result.HasCollided);
        Assert.Equal(0.5, result.TimeOfImpact, precision: 6);
        Assert.Equal(5.0, result.ContactPoint.X, precision: 6);
        Assert.Equal(1.0, result.ContactPoint.Y, precision: 6);
    }

    [Fact]
    public void Detect_InitiallyOverlappingCirclesAndPointCircles_ShouldCollideAtTimeZero()
    {
        SweptCircle first = SweptCircle.Create(
            Vector2D.Create(0.0, 0.0).Value,
            Vector2D.Create(5.0, 0.0).Value,
            radius: 2.0).Value;

        SweptCircle second = SweptCircle.Create(
            Vector2D.Create(1.0, 0.0).Value,
            Vector2D.Create(1.0, 0.0).Value,
            radius: 2.0).Value;

        CollisionResult overlap = _detector.Detect(first, second);
        Assert.True(overlap.HasCollided);
        Assert.Equal(0.0, overlap.TimeOfImpact);
        Assert.Equal(0.5, overlap.ContactPoint.X, precision: 6);

        SweptCircle pointA = SweptCircle.Create(Vector2D.Zero, Vector2D.Zero, radius: 0.0).Value;
        SweptCircle pointB = SweptCircle.Create(Vector2D.Zero, Vector2D.Zero, radius: 0.0).Value;

        CollisionResult pointOverlap = _detector.Detect(pointA, pointB);
        Assert.True(pointOverlap.HasCollided);
        Assert.Equal(0.0, pointOverlap.TimeOfImpact);
        Assert.Equal(Vector2D.Zero, pointOverlap.ContactPoint);
    }

    [Fact]
    public void Detect_NonIntersectingScenarios_ShouldReturnNone()
    {
        // 1. Stationary separated (a <= Epsilon)
        SweptCircle stationaryA = SweptCircle.Create(Vector2D.Zero, Vector2D.Zero, 1.0).Value;
        SweptCircle stationaryB = SweptCircle.Create(Vector2D.Create(10.0, 0.0).Value, Vector2D.Create(10.0, 0.0).Value, 1.0).Value;
        Assert.False(_detector.Detect(stationaryA, stationaryB).HasCollided);

        // 2. Moving apart (halfB >= 0)
        SweptCircle movingLeft = SweptCircle.Create(Vector2D.Zero, Vector2D.Create(-5.0, 0.0).Value, 1.0).Value;
        SweptCircle movingRight = SweptCircle.Create(Vector2D.Create(5.0, 0.0).Value, Vector2D.Create(10.0, 0.0).Value, 1.0).Value;
        Assert.False(_detector.Detect(movingLeft, movingRight).HasCollided);

        // 3. Passing parallel without touching (discriminant < 0)
        SweptCircle highPass = SweptCircle.Create(Vector2D.Create(0.0, 5.0).Value, Vector2D.Create(10.0, 5.0).Value, 1.0).Value;
        SweptCircle target = SweptCircle.Create(Vector2D.Create(5.0, 0.0).Value, Vector2D.Create(5.0, 0.0).Value, 1.0).Value;
        Assert.False(_detector.Detect(highPass, target).HasCollided);

        // 4. Converging but would impact after t > 1.0
        SweptCircle slowMissile = SweptCircle.Create(Vector2D.Zero, Vector2D.Create(2.0, 0.0).Value, 0.5).Value;
        SweptCircle farTarget = SweptCircle.Create(Vector2D.Create(10.0, 0.0).Value, Vector2D.Create(10.0, 0.0).Value, 1.0).Value;
        Assert.False(_detector.Detect(slowMissile, farTarget).HasCollided);
    }

    [Fact]
    public void CollisionDomainEvents_ShouldStoreImmutableMetadata()
    {
        Guid eventId = Guid.NewGuid();
        DateTimeOffset now = new(2026, 12, 5, 10, 0, 0, TimeSpan.Zero);
        Vector2D point = Vector2D.Create(4.0, 2.0).Value;
        MissileId missileId = MissileId.New();
        ShipId shipId = ShipId.New();
        FleetId fleetId = FleetId.New();

        CollisionDetectedEvent collisionEvent = new(eventId, now, 7, 0.25, point);
        DirectHitRecordedEvent hitEvent = new(eventId, now, 7, missileId, shipId, fleetId, 0.25, point, 40);

        Assert.Equal(eventId, collisionEvent.EventId);
        Assert.Equal(now, collisionEvent.OccurredAtUtc);
        Assert.Equal(7, collisionEvent.TickNumber);
        Assert.Equal(0.25, collisionEvent.TimeOfImpact);
        Assert.Equal(point, collisionEvent.ContactPoint);

        Assert.Equal(eventId, hitEvent.EventId);
        Assert.Equal(now, hitEvent.OccurredAtUtc);
        Assert.Equal(7, hitEvent.TickNumber);
        Assert.Equal(missileId, hitEvent.MissileId);
        Assert.Equal(shipId, hitEvent.TargetShipId);
        Assert.Equal(fleetId, hitEvent.TargetFleetId);
        Assert.Equal(0.25, hitEvent.TimeOfImpact);
        Assert.Equal(point, hitEvent.ContactPoint);
        Assert.Equal(40, hitEvent.RawDamage);
    }

    [Fact]
    public void Detect_LargeCoordinatesCatastrophicCancellationAndMovingPoints_ShouldStayNumericallyStable()
    {
        // High coordinates (1e80): old quadratic formulation overflowed to NaN
        SweptCircle farMissile = SweptCircle.Create(
            Vector2D.Create(0.0, 0.0).Value,
            Vector2D.Create(2e80, 0.0).Value,
            radius: 1.0).Value;
        SweptCircle farShip = SweptCircle.Create(
            Vector2D.Create(1e80, 0.0).Value,
            Vector2D.Create(1e80, 0.0).Value,
            radius: 1.0).Value;
        CollisionResult farHit = _detector.Detect(farMissile, farShip);
        Assert.True(farHit.HasCollided);
        Assert.InRange(farHit.TimeOfImpact, 0.499, 0.501);

        // Catastrophic cancellation regression: |p|=1e8, miss by 1.2 > combinedRadius 1.0 must NOT hit
        SweptCircle nearMiss = SweptCircle.Create(
            Vector2D.Create(0.0, 1.2).Value,
            Vector2D.Create(2e8, 1.2).Value,
            radius: 0.5).Value;
        SweptCircle offsetTarget = SweptCircle.Create(
            Vector2D.Create(1e8, 0.0).Value,
            Vector2D.Create(1e8, 0.0).Value,
            radius: 0.5).Value;
        Assert.False(_detector.Detect(nearMiss, offsetTarget).HasCollided);

        // Two moving zero-radius points colliding head-on (covers combinedRadius == 0.0 path)
        SweptCircle movingPointA = SweptCircle.Create(
            Vector2D.Create(0.0, 0.0).Value,
            Vector2D.Create(10.0, 0.0).Value,
            radius: 0.0).Value;
        SweptCircle movingPointB = SweptCircle.Create(
            Vector2D.Create(10.0, 0.0).Value,
            Vector2D.Create(0.0, 0.0).Value,
            radius: 0.0).Value;
        CollisionResult pointHit = _detector.Detect(movingPointA, movingPointB);
        Assert.True(pointHit.HasCollided);
        Assert.Equal(0.5, pointHit.TimeOfImpact, precision: 6);
        Assert.Equal(Vector2D.Create(5.0, 0.0).Value, pointHit.ContactPoint);
    }

    [Fact]
    public void PhysicsValueObjectsAndEvents_JsonRoundTripAndValidation_ShouldEnforceInvariants()
    {
        JsonSerializerOptions options = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault };

        SweptCircle circle = SweptCircle.Create(Vector2D.Zero, Vector2D.Create(10.0, 0.0).Value, 0.0).Value;
        SweptCircle roundTrippedCircle = JsonSerializer.Deserialize<SweptCircle>(
            JsonSerializer.Serialize(circle, options), options);
        Assert.Equal(circle, roundTrippedCircle);
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<SweptCircle>(
            "{\"StartPosition\":{\"X\":0,\"Y\":0},\"EndPosition\":{\"X\":1,\"Y\":0},\"Radius\":-1}", options));

        CollisionResult none = CollisionResult.None;
        Assert.Equal(none, JsonSerializer.Deserialize<CollisionResult>(JsonSerializer.Serialize(none, options), options));
        CollisionResult hit = CollisionResult.Hit(0.0, Vector2D.Zero);
        Assert.Equal(hit, JsonSerializer.Deserialize<CollisionResult>(JsonSerializer.Serialize(hit, options), options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<CollisionResult>(
            "{\"HasCollided\":false,\"TimeOfImpact\":0.5,\"ContactPoint\":{\"X\":0,\"Y\":0}}", options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<CollisionResult>(
            "{\"HasCollided\":false,\"TimeOfImpact\":0,\"ContactPoint\":{\"X\":1,\"Y\":0}}", options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<CollisionResult>(
            "{\"HasCollided\":true,\"TimeOfImpact\":1.5,\"ContactPoint\":{\"X\":0,\"Y\":0}}", options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<CollisionResult>(
            "{\"HasCollided\":true,\"TimeOfImpact\":-0.1,\"ContactPoint\":{\"X\":0,\"Y\":0}}", options));

        Guid eventId = Guid.NewGuid();
        DateTimeOffset offsetTime = new(2026, 12, 5, 13, 0, 0, TimeSpan.FromHours(3));
        Vector2D point = Vector2D.Create(4.0, 2.0).Value;
        MissileId missileId = MissileId.New();
        ShipId shipId = ShipId.New();
        FleetId fleetId = FleetId.New();

        CollisionDetectedEvent collision = new(eventId, offsetTime, 0, 0.0, point);
        Assert.Equal(TimeSpan.Zero, collision.OccurredAtUtc.Offset);
        Assert.Equal(collision, JsonSerializer.Deserialize<CollisionDetectedEvent>(
            JsonSerializer.Serialize(collision, options), options));

        Assert.Throws<ArgumentException>(() => new CollisionDetectedEvent(Guid.Empty, offsetTime, 0, 0.5, point));
        Assert.Throws<ArgumentException>(() => new CollisionDetectedEvent(eventId, default, 0, 0.5, point));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CollisionDetectedEvent(eventId, offsetTime, -1, 0.5, point));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CollisionDetectedEvent(eventId, offsetTime, 0, -0.1, point));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CollisionDetectedEvent(eventId, offsetTime, 0, 1.1, point));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CollisionDetectedEvent(eventId, offsetTime, 0, double.NaN, point));

        DirectHitRecordedEvent directHit = new(eventId, offsetTime, 0, missileId, shipId, fleetId, 0.0, point, 10);
        Assert.Equal(TimeSpan.Zero, directHit.OccurredAtUtc.Offset);
        Assert.Equal(directHit, JsonSerializer.Deserialize<DirectHitRecordedEvent>(
            JsonSerializer.Serialize(directHit, options), options));

        Assert.Throws<ArgumentException>(() => new DirectHitRecordedEvent(Guid.Empty, offsetTime, 0, missileId, shipId, fleetId, 0.5, point, 10));
        Assert.Throws<ArgumentException>(() => new DirectHitRecordedEvent(eventId, default, 0, missileId, shipId, fleetId, 0.5, point, 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DirectHitRecordedEvent(eventId, offsetTime, -1, missileId, shipId, fleetId, 0.5, point, 10));
        Assert.Throws<ArgumentException>(() => new DirectHitRecordedEvent(eventId, offsetTime, 0, default, shipId, fleetId, 0.5, point, 10));
        Assert.Throws<ArgumentException>(() => new DirectHitRecordedEvent(eventId, offsetTime, 0, missileId, default, fleetId, 0.5, point, 10));
        Assert.Throws<ArgumentException>(() => new DirectHitRecordedEvent(eventId, offsetTime, 0, missileId, shipId, default, 0.5, point, 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DirectHitRecordedEvent(eventId, offsetTime, 0, missileId, shipId, fleetId, -0.1, point, 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DirectHitRecordedEvent(eventId, offsetTime, 0, missileId, shipId, fleetId, 1.1, point, 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DirectHitRecordedEvent(eventId, offsetTime, 0, missileId, shipId, fleetId, double.NaN, point, 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DirectHitRecordedEvent(eventId, offsetTime, 0, missileId, shipId, fleetId, 0.5, point, 0));
    }
}
