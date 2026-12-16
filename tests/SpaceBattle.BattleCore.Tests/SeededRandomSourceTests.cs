using SpaceBattle.BattleCore.Randomness;

namespace SpaceBattle.BattleCore.Tests;

public sealed class SeededRandomSourceTests
{
    [Fact]
    public void SameSeed_ShouldProduceIdenticalDeterministicSequencesAndDifferentSeedsShouldDiverge()
    {
        SeededRandomSource first = new(42);
        SeededRandomSource second = new(42);
        SeededRandomSource different = new(99);

        Assert.Equal(42, first.Seed);

        bool anyDifference = false;
        for (int i = 0; i < 20; i++)
        {
            int a = first.NextInt(10, 50);
            int b = second.NextInt(10, 50);
            int c = different.NextInt(10, 50);
            Assert.Equal(a, b);
            Assert.InRange(a, 10, 49);

            if (a != c)
            {
                anyDifference = true;
            }

            double da = first.NextDouble();
            double db = second.NextDouble();
            Assert.Equal(da, db);
            Assert.True(da >= 0.0 && da < 1.0);
        }

        Assert.True(anyDifference);
        Assert.Equal(-10, first.NextInt(-10, -9));
        int wideValue = first.NextInt(int.MinValue, int.MaxValue);
        Assert.True(wideValue >= int.MinValue && wideValue < int.MaxValue);
    }

    [Theory]
    [InlineData(5, 5)]
    [InlineData(10, 3)]
    public void NextInt_WhenRangeIsInvalid_ShouldThrowArgumentOutOfRangeException(int minInclusive, int maxExclusive)
    {
        SeededRandomSource random = new(1);

        Assert.Throws<ArgumentOutOfRangeException>(() => random.NextInt(minInclusive, maxExclusive));
    }
}
