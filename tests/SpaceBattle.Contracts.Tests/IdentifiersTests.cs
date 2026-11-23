using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.Contracts.Tests;

public sealed class IdentifiersTests
{
    [Fact]
    public void GuidIdentifiers_New_ShouldCreateNonEmptyUniqueIds()
    {
        SessionId session1 = SessionId.New();
        SessionId session2 = SessionId.New();
        PlayerId player = PlayerId.New();
        FleetId fleet = FleetId.New();
        ShipId ship = ShipId.New();
        MissileId missile = MissileId.New();

        Assert.False(session1.IsEmpty);
        Assert.NotEqual(session1, session2);
        Assert.False(player.IsEmpty);
        Assert.False(fleet.IsEmpty);
        Assert.False(ship.IsEmpty);
        Assert.False(missile.IsEmpty);
    }

    [Fact]
    public void GuidIdentifiers_FromEmptyGuid_ShouldThrowArgumentException()
    {
        Assert.Throws<ArgumentException>(() => SessionId.From(Guid.Empty));
        Assert.Throws<ArgumentException>(() => PlayerId.From(Guid.Empty));
        Assert.Throws<ArgumentException>(() => FleetId.From(Guid.Empty));
        Assert.Throws<ArgumentException>(() => ShipId.From(Guid.Empty));
        Assert.Throws<ArgumentException>(() => MissileId.From(Guid.Empty));
    }

    [Fact]
    public void GuidIdentifiers_ParseAndToString_ShouldRoundTrip()
    {
        Guid raw = Guid.Parse("11111111-2222-3333-4444-555555555555");
        SessionId id = SessionId.From(raw);

        Assert.Equal(id, SessionId.Parse(id.ToString()));
        Assert.Equal(raw.ToString("D"), id.ToString());
    }

    [Fact]
    public void GuidIdentifiers_ComparisonOperators_ShouldBeDeterministic()
    {
        PlayerId smaller = PlayerId.Parse("00000000-0000-0000-0000-000000000001");
        PlayerId larger = PlayerId.Parse("00000000-0000-0000-0000-000000000002");

        Assert.True(smaller < larger);
        Assert.True(smaller <= larger);
        Assert.True(larger > smaller);
        Assert.True(larger >= smaller);
        Assert.True(smaller.CompareTo(larger) < 0);
    }

    [Fact]
    public void StringIdentifiers_Create_ShouldTrimAndCompareOrdinally()
    {
        SeasonId season = SeasonId.Create("  2026-S1  ");
        RuleId ammoRule = RuleId.Create(" rules.ammo ");
        RuleId fuelRule = RuleId.Create("rules.fuel");

        Assert.Equal("2026-S1", season.Value);
        Assert.False(season.IsEmpty);
        Assert.Equal("rules.ammo", ammoRule.Value);
        Assert.True(ammoRule < fuelRule);
        Assert.True(fuelRule > ammoRule);
        Assert.Equal(RuleId.Create("rules.ammo"), ammoRule);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void StringIdentifiers_CreateWithBlankValue_ShouldThrowArgumentException(string invalid)
    {
        Assert.Throws<ArgumentException>(() => SeasonId.Create(invalid));
        Assert.Throws<ArgumentException>(() => RuleId.Create(invalid));
    }

    [Fact]
    public void DefaultIdentifiers_ShouldBeEmptyAndSafeToUse()
    {
        SessionId defaultSession = default;
        SeasonId defaultSeason = default;
        RuleId defaultRule = default;

        Assert.True(defaultSession.IsEmpty);
        Assert.True(defaultSeason.IsEmpty);
        Assert.True(defaultRule.IsEmpty);
        Assert.Equal(string.Empty, defaultSeason.ToString());
        Assert.Equal(string.Empty, defaultRule.ToString());
    }
}
