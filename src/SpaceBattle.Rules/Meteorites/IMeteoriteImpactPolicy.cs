using SpaceBattle.BattleCore.Entities;

namespace SpaceBattle.Rules.Meteorites;

/// <summary>
/// Strategy port determining damage, lethality, and meteorite survival upon collisions with ships and missiles (Flow 4.5).
/// </summary>
public interface IMeteoriteImpactPolicy
{
    MeteoriteShipImpactOutcome EvaluateShipImpact(MeteoriteEntity meteorite, SpaceShip ship);

    MeteoriteMissileImpactOutcome EvaluateMissileImpact(MeteoriteEntity meteorite);
}
