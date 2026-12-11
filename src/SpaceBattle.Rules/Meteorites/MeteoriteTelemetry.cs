using System.Text.Json.Serialization;

using SpaceBattle.BattleCore.Primitives;

namespace SpaceBattle.Rules.Meteorites;

/// <summary>
/// Immutable validated telemetry projection of a single meteorite for <see cref="CosmicHazardsRadar"/> (Flow 4.4).
/// </summary>
public sealed record MeteoriteTelemetry
{
    [JsonConstructor]
    public MeteoriteTelemetry(
        MeteoriteId meteoriteId,
        Vector2D position,
        Vector2D velocity,
        double radius,
        double impactForce,
        int spawnedAtTick,
        bool isActive)
    {
        if (meteoriteId.IsEmpty)
        {
            throw new ArgumentException("MeteoriteId cannot be empty.", nameof(meteoriteId));
        }

        if (velocity == Vector2D.Zero)
        {
            throw new ArgumentException("Meteorite velocity cannot be zero.", nameof(velocity));
        }

        if (!double.IsFinite(radius) || radius <= 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(radius),
                radius,
                "Meteorite radius must be a strictly positive finite number.");
        }

        if (!double.IsFinite(impactForce) || impactForce <= 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(impactForce),
                impactForce,
                "Meteorite impact force must be a strictly positive finite number.");
        }

        if (spawnedAtTick < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(spawnedAtTick),
                spawnedAtTick,
                "SpawnedAtTick cannot be negative.");
        }

        MeteoriteId = meteoriteId;
        Position = position;
        Velocity = velocity;
        Radius = radius;
        ImpactForce = impactForce;
        SpawnedAtTick = spawnedAtTick;
        IsActive = isActive;
    }

    public MeteoriteId MeteoriteId { get; }

    public Vector2D Position { get; }

    public Vector2D Velocity { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public double Radius { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public double ImpactForce { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int SpawnedAtTick { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public bool IsActive { get; }
}
