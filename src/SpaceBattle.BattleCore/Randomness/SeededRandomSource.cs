namespace SpaceBattle.BattleCore.Randomness;

/// <summary>
/// Seeded deterministic implementation of <see cref="IRandomSource"/>.
/// </summary>
public sealed class SeededRandomSource : IRandomSource
{
    private readonly System.Random _random;

    public SeededRandomSource(int seed)
    {
        Seed = seed;
        _random = new System.Random(seed);
    }

    public int Seed { get; }

    public int NextInt(int minInclusive, int maxExclusive)
    {
        if (minInclusive >= maxExclusive)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxExclusive),
                maxExclusive,
                "maxExclusive must be strictly greater than minInclusive.");
        }

        return _random.Next(minInclusive, maxExclusive);
    }

    public double NextDouble()
    {
        return _random.NextDouble();
    }
}
