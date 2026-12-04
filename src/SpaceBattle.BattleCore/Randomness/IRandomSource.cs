namespace SpaceBattle.BattleCore.Randomness;

/// <summary>
/// Deterministic randomness port replacing ambient Random.Shared inside domain contexts.
/// </summary>
public interface IRandomSource
{
    int NextInt(int minInclusive, int maxExclusive);

    double NextDouble();
}
