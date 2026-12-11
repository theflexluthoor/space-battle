using SpaceBattle.BattleCore.Physics;

namespace SpaceBattle.Rules.Meteorites;

/// <summary>
/// Continuous swept trajectory of an active meteorite over a single simulation tick for CCD reuse (Flow 4.5, HS-7).
/// </summary>
public sealed record MeteoriteTickTrajectory(
    MeteoriteId MeteoriteId,
    SweptCircle Sweep);
