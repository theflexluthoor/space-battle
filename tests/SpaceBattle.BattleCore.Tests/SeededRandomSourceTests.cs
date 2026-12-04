using SpaceBattle.BattleCore.Randomness;

namespace SpaceBattle.BattleCore.Tests;

public sealed class SeededRandomSourceTests
{
    [Fact]
    public void SameSeed_ShouldProduceIdenticalDeterministicSequences()
    {
        SeededRandomSource first = new(42);
        SeededRandomSource second = new(42);

        Assert.Equal(42, first.Seed);

        for (int i = 0; i < 20; i++)
        {
            int a = first.NextInt(10, 50);
            int b = second.NextInt(10, 50);
            Assert.Equal(a, b);
            Assert.InRange(a, 10, 49);

            double da = first.NextDouble();
            double db = second.NextDouble();
            Assert.Equal(da, db);
            Assert.InRange(da, 0.0, 1.0);
        }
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
