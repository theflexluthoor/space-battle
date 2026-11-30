using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.Contracts.Tests;

public sealed class IdentifiersTests
{
    private const string SmallGuid = "00000000-0000-0000-0000-000000000001";
    private const string LargeGuid = "00000000-0000-0000-0000-000000000002";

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
    public void SessionId_ParseToStringAndComparisons_ShouldWorkDeterministically()
    {
        SessionId small = SessionId.From(Guid.Parse(SmallGuid));
        SessionId smallCopy = SessionId.Parse(small.ToString());
        SessionId large = SessionId.Parse(LargeGuid);
        SessionId largeCopy = SessionId.Parse(LargeGuid);

        Assert.Equal(small, smallCopy);
        Assert.Equal(SmallGuid, small.ToString());
        Assert.True(small < large);
        Assert.True(small <= large);
        Assert.True(small <= smallCopy);
        Assert.True(large > small);
        Assert.True(large >= small);
        Assert.True(large >= largeCopy);
        Assert.True(small.CompareTo(large) < 0);
    }

    [Fact]
    public void PlayerId_ParseToStringAndComparisons_ShouldWorkDeterministically()
    {
        PlayerId small = PlayerId.From(Guid.Parse(SmallGuid));
        PlayerId smallCopy = PlayerId.Parse(small.ToString());
        PlayerId large = PlayerId.Parse(LargeGuid);
        PlayerId largeCopy = PlayerId.Parse(LargeGuid);

        Assert.Equal(small, smallCopy);
        Assert.Equal(SmallGuid, small.ToString());
        Assert.True(small < large);
        Assert.True(small <= large);
        Assert.True(small <= smallCopy);
        Assert.True(large > small);
        Assert.True(large >= small);
        Assert.True(large >= largeCopy);
        Assert.True(small.CompareTo(large) < 0);
    }

    [Fact]
    public void FleetId_ParseToStringAndComparisons_ShouldWorkDeterministically()
    {
        FleetId small = FleetId.From(Guid.Parse(SmallGuid));
        FleetId smallCopy = FleetId.Parse(small.ToString());
        FleetId large = FleetId.Parse(LargeGuid);
        FleetId largeCopy = FleetId.Parse(LargeGuid);

        Assert.Equal(small, smallCopy);
        Assert.Equal(SmallGuid, small.ToString());
        Assert.True(small < large);
        Assert.True(small <= large);
        Assert.True(small <= smallCopy);
        Assert.True(large > small);
        Assert.True(large >= small);
        Assert.True(large >= largeCopy);
        Assert.True(small.CompareTo(large) < 0);
    }

    [Fact]
    public void ShipId_ParseToStringAndComparisons_ShouldWorkDeterministically()
    {
        ShipId small = ShipId.From(Guid.Parse(SmallGuid));
        ShipId smallCopy = ShipId.Parse(small.ToString());
        ShipId large = ShipId.Parse(LargeGuid);
        ShipId largeCopy = ShipId.Parse(LargeGuid);

        Assert.Equal(small, smallCopy);
        Assert.Equal(SmallGuid, small.ToString());
        Assert.True(small < large);
        Assert.True(small <= large);
        Assert.True(small <= smallCopy);
        Assert.True(large > small);
        Assert.True(large >= small);
        Assert.True(large >= largeCopy);
        Assert.True(small.CompareTo(large) < 0);
    }

    [Fact]
    public void MissileId_ParseToStringAndComparisons_ShouldWorkDeterministically()
    {
        MissileId small = MissileId.From(Guid.Parse(SmallGuid));
        MissileId smallCopy = MissileId.Parse(small.ToString());
        MissileId large = MissileId.Parse(LargeGuid);
        MissileId largeCopy = MissileId.Parse(LargeGuid);

        Assert.Equal(small, smallCopy);
        Assert.Equal(SmallGuid, small.ToString());
        Assert.True(small < large);
        Assert.True(small <= large);
        Assert.True(small <= smallCopy);
        Assert.True(large > small);
        Assert.True(large >= small);
        Assert.True(large >= largeCopy);
        Assert.True(small.CompareTo(large) < 0);
    }

    [Fact]
    public void SeasonId_CreateEqualsHashCodeAndComparisons_ShouldWorkOrdinally()
    {
        SeasonId s1 = SeasonId.Create("  2026-S1  ");
        SeasonId s1Copy = SeasonId.Create("2026-S1");
        SeasonId s2 = SeasonId.Create("2026-S2");
        SeasonId s2Copy = SeasonId.Create("2026-S2");

        Assert.Equal("2026-S1", s1.Value);
        Assert.Equal("2026-S1", s1.ToString());
        Assert.False(s1.IsEmpty);
        Assert.True(s1.Equals(s1Copy));
        Assert.Equal(s1.GetHashCode(), s1Copy.GetHashCode());
        Assert.True(s1 < s2);
        Assert.True(s1 <= s2);
        Assert.True(s1 <= s1Copy);
        Assert.True(s2 > s1);
        Assert.True(s2 >= s1);
        Assert.True(s2 >= s2Copy);
    }

    [Fact]
    public void RuleId_CreateEqualsHashCodeAndComparisons_ShouldWorkOrdinally()
    {
        RuleId ammo = RuleId.Create(" rules.ammo ");
        RuleId ammoCopy = RuleId.Create("rules.ammo");
        RuleId fuel = RuleId.Create("rules.fuel");
        RuleId fuelCopy = RuleId.Create("rules.fuel");

        Assert.Equal("rules.ammo", ammo.Value);
        Assert.Equal("rules.ammo", ammo.ToString());
        Assert.False(ammo.IsEmpty);
        Assert.True(ammo.Equals(ammoCopy));
        Assert.Equal(ammo.GetHashCode(), ammoCopy.GetHashCode());
        Assert.True(ammo < fuel);
        Assert.True(ammo <= fuel);
        Assert.True(ammo <= ammoCopy);
        Assert.True(fuel > ammo);
        Assert.True(fuel >= ammo);
        Assert.True(fuel >= fuelCopy);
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
        PlayerId defaultPlayer = default;
        FleetId defaultFleet = default;
        ShipId defaultShip = default;
        MissileId defaultMissile = default;
        SeasonId defaultSeason = default;
        RuleId defaultRule = default;

        Assert.True(defaultSession.IsEmpty);
        Assert.True(defaultPlayer.IsEmpty);
        Assert.True(defaultFleet.IsEmpty);
        Assert.True(defaultShip.IsEmpty);
        Assert.True(defaultMissile.IsEmpty);
        Assert.True(defaultSeason.IsEmpty);
        Assert.True(defaultRule.IsEmpty);
        Assert.Equal(string.Empty, defaultSeason.ToString());
        Assert.Equal(string.Empty, defaultRule.ToString());
    }
}
