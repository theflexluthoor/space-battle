namespace SpaceBattle.Rules.Meteorites;

/// <summary>
/// Evaluated consequence of a meteorite colliding with an operational ship (Flow 4.5).
/// </summary>
public readonly record struct MeteoriteShipImpactOutcome(
    bool IsFatal,
    int RawDamage,
    bool DestroyMeteorite);

/// <summary>
/// Evaluated consequence of a missile colliding with a meteorite (Flow 4.5).
/// The missile is always destroyed on impact; <see cref="DestroyMeteorite"/> controls whether the meteorite also disintegrates.
/// </summary>
public readonly record struct MeteoriteMissileImpactOutcome(
    bool DestroyMeteorite);
