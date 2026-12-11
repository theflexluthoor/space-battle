using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.BattleCore.Randomness;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.Rules.Meteorites;

/// <summary>
/// Strategy/Factory port governing periodic deterministic meteorite spawning on sector boundaries (Flow 4.4; DIP/OCP).
/// </summary>
public interface IMeteoriteSpawner
{
    bool ShouldSpawn(int tickNumber, int activeMeteoriteCount);

    DomainResult<MeteoriteEntity> Spawn(
        MeteoriteId meteoriteId,
        SectorBounds sectorBounds,
        int tickNumber,
        IRandomSource randomSource,
        TimeProvider timeProvider);
}
