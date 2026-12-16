using System.Text.Json;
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
    public void GuidIdentifiers_ParseInvalidValues_ShouldThrow()
    {
        Assert.Throws<ArgumentNullException>(() => SessionId.Parse(null!));
        Assert.Throws<ArgumentException>(() => SessionId.Parse("   "));
        Assert.Throws<ArgumentException>(() => SessionId.Parse(Guid.Empty.ToString()));
        Assert.Throws<FormatException>(() => SessionId.Parse("not-a-guid"));

        Assert.Throws<ArgumentNullException>(() => PlayerId.Parse(null!));
        Assert.Throws<ArgumentException>(() => PlayerId.Parse("   "));
        Assert.Throws<ArgumentException>(() => PlayerId.Parse(Guid.Empty.ToString()));
        Assert.Throws<FormatException>(() => PlayerId.Parse("not-a-guid"));

        Assert.Throws<ArgumentNullException>(() => FleetId.Parse(null!));
        Assert.Throws<ArgumentException>(() => FleetId.Parse("   "));
        Assert.Throws<ArgumentException>(() => FleetId.Parse(Guid.Empty.ToString()));
        Assert.Throws<FormatException>(() => FleetId.Parse("not-a-guid"));

        Assert.Throws<ArgumentNullException>(() => ShipId.Parse(null!));
        Assert.Throws<ArgumentException>(() => ShipId.Parse("   "));
        Assert.Throws<ArgumentException>(() => ShipId.Parse(Guid.Empty.ToString()));
        Assert.Throws<FormatException>(() => ShipId.Parse("not-a-guid"));

        Assert.Throws<ArgumentNullException>(() => MissileId.Parse(null!));
        Assert.Throws<ArgumentException>(() => MissileId.Parse("   "));
        Assert.Throws<ArgumentException>(() => MissileId.Parse(Guid.Empty.ToString()));
        Assert.Throws<FormatException>(() => MissileId.Parse("not-a-guid"));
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
        Assert.False(large < small);
        Assert.False(small < smallCopy);
        Assert.True(small <= large);
        Assert.True(small <= smallCopy);
        Assert.False(large <= small);
        Assert.True(large > small);
        Assert.False(small > large);
        Assert.False(large > largeCopy);
        Assert.True(large >= small);
        Assert.True(large >= largeCopy);
        Assert.False(small >= large);
        Assert.True(small.CompareTo(large) < 0);
        Assert.Equal(0, small.CompareTo(smallCopy));
        Assert.True(large.CompareTo(small) > 0);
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
        Assert.False(large < small);
        Assert.True(small <= large);
        Assert.True(small <= smallCopy);
        Assert.False(large <= small);
        Assert.True(large > small);
        Assert.False(small > large);
        Assert.True(large >= small);
        Assert.True(large >= largeCopy);
        Assert.False(small >= large);
        Assert.True(small.CompareTo(large) < 0);
        Assert.Equal(0, small.CompareTo(smallCopy));
        Assert.True(large.CompareTo(small) > 0);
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
        Assert.False(large < small);
        Assert.True(small <= large);
        Assert.True(small <= smallCopy);
        Assert.False(large <= small);
        Assert.True(large > small);
        Assert.False(small > large);
        Assert.True(large >= small);
        Assert.True(large >= largeCopy);
        Assert.False(small >= large);
        Assert.True(small.CompareTo(large) < 0);
        Assert.Equal(0, small.CompareTo(smallCopy));
        Assert.True(large.CompareTo(small) > 0);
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
        Assert.False(large < small);
        Assert.True(small <= large);
        Assert.True(small <= smallCopy);
        Assert.False(large <= small);
        Assert.True(large > small);
        Assert.False(small > large);
        Assert.True(large >= small);
        Assert.True(large >= largeCopy);
        Assert.False(small >= large);
        Assert.True(small.CompareTo(large) < 0);
        Assert.Equal(0, small.CompareTo(smallCopy));
        Assert.True(large.CompareTo(small) > 0);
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
        Assert.False(large < small);
        Assert.True(small <= large);
        Assert.True(small <= smallCopy);
        Assert.False(large <= small);
        Assert.True(large > small);
        Assert.False(small > large);
        Assert.True(large >= small);
        Assert.True(large >= largeCopy);
        Assert.False(small >= large);
        Assert.True(small.CompareTo(large) < 0);
        Assert.Equal(0, small.CompareTo(smallCopy));
        Assert.True(large.CompareTo(small) > 0);
    }

    [Fact]
    public void SeasonId_CreateEqualsHashCodeAndComparisons_ShouldWorkOrdinally()
    {
        SeasonId upper = SeasonId.Create("A");
        SeasonId lower = SeasonId.Create("a");
        SeasonId s1 = SeasonId.Create("  2026-S1  ");
        SeasonId s1Copy = SeasonId.Create("2026-S1");
        SeasonId s2 = SeasonId.Create("2026-S2");
        SeasonId s2Copy = SeasonId.Create("2026-S2");

        Assert.Equal("2026-S1", s1.Value);
        Assert.Equal("2026-S1", s1.ToString());
        Assert.False(s1.IsEmpty);
        Assert.True(s1.Equals(s1Copy));
        Assert.False(s1.Equals(s2));
        Assert.Equal(s1.GetHashCode(), s1Copy.GetHashCode());
        Assert.True(upper < lower);
        Assert.True(s1 < s2);
        Assert.False(s2 < s1);
        Assert.True(s1 <= s2);
        Assert.True(s1 <= s1Copy);
        Assert.False(s2 <= s1);
        Assert.True(s2 > s1);
        Assert.False(s1 > s2);
        Assert.True(s2 >= s1);
        Assert.True(s2 >= s2Copy);
        Assert.False(s1 >= s2);
    }

    [Fact]
    public void RuleId_CreateEqualsHashCodeAndComparisons_ShouldWorkOrdinally()
    {
        RuleId upper = RuleId.Create("A");
        RuleId lower = RuleId.Create("a");
        RuleId ammo = RuleId.Create(" rules.ammo ");
        RuleId ammoCopy = RuleId.Create("rules.ammo");
        RuleId fuel = RuleId.Create("rules.fuel");
        RuleId fuelCopy = RuleId.Create("rules.fuel");

        Assert.Equal("rules.ammo", ammo.Value);
        Assert.Equal("rules.ammo", ammo.ToString());
        Assert.False(ammo.IsEmpty);
        Assert.True(ammo.Equals(ammoCopy));
        Assert.False(ammo.Equals(fuel));
        Assert.Equal(ammo.GetHashCode(), ammoCopy.GetHashCode());
        Assert.True(upper < lower);
        Assert.True(ammo < fuel);
        Assert.False(fuel < ammo);
        Assert.True(ammo <= fuel);
        Assert.True(ammo <= ammoCopy);
        Assert.False(fuel <= ammo);
        Assert.True(fuel > ammo);
        Assert.False(ammo > fuel);
        Assert.True(fuel >= ammo);
        Assert.True(fuel >= fuelCopy);
        Assert.False(ammo >= fuel);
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
    public void StringIdentifiers_CreateWithNull_ShouldThrowArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => SeasonId.Create(null!));
        Assert.Throws<ArgumentNullException>(() => RuleId.Create(null!));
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
        Assert.True(defaultSeason.Equals(default));
        Assert.Equal(defaultSeason.GetHashCode(), default(SeasonId).GetHashCode());
        Assert.Equal(0, defaultSeason.CompareTo(default));
        Assert.True(defaultSeason < SeasonId.Create("2026-S1"));
        Assert.True(defaultRule.Equals(default));
        Assert.Equal(defaultRule.GetHashCode(), default(RuleId).GetHashCode());
        Assert.Equal(0, defaultRule.CompareTo(default));
        Assert.True(defaultRule < RuleId.Create("rules.fuel"));
    }

    [Fact]
    public void AllIdentifiers_JsonRoundTripAndDictionaryKeys_ShouldPreserveValues()
    {
        SessionId sessionId = SessionId.Parse(SmallGuid);
        PlayerId playerId = PlayerId.Parse(SmallGuid);
        FleetId fleetId = FleetId.Parse(SmallGuid);
        ShipId shipId = ShipId.Parse(SmallGuid);
        MissileId missileId = MissileId.Parse(SmallGuid);
        SeasonId seasonId = SeasonId.Create("2026-S1");
        RuleId ruleId = RuleId.Create("rules.fuel");

        AssertJsonRoundTrip(sessionId, $"\"{SmallGuid}\"");
        AssertJsonRoundTrip(playerId, $"\"{SmallGuid}\"");
        AssertJsonRoundTrip(fleetId, $"\"{SmallGuid}\"");
        AssertJsonRoundTrip(shipId, $"\"{SmallGuid}\"");
        AssertJsonRoundTrip(missileId, $"\"{SmallGuid}\"");
        AssertJsonRoundTrip(seasonId, "\"2026-S1\"");
        AssertJsonRoundTrip(ruleId, "\"rules.fuel\"");

        AssertDictionaryKeyRoundTrip(sessionId);
        AssertDictionaryKeyRoundTrip(playerId);
        AssertDictionaryKeyRoundTrip(fleetId);
        AssertDictionaryKeyRoundTrip(shipId);
        AssertDictionaryKeyRoundTrip(missileId);
        AssertDictionaryKeyRoundTrip(seasonId);
        AssertDictionaryKeyRoundTrip(ruleId);
    }

    [Fact]
    public void AllIdentifiers_InvalidOrEmptyJson_ShouldThrowJsonException()
    {
        string emptyGuidJson = $"\"{Guid.Empty:D}\"";

        Assert.Throws<JsonException>(() => JsonSerializer.Serialize(default(SessionId)));
        Assert.Throws<JsonException>(() => JsonSerializer.Serialize(new Dictionary<SessionId, int> { [default] = 1 }));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<SessionId>("123"));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<SessionId>("\"not-a-guid\""));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<SessionId>(emptyGuidJson));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Dictionary<PlayerId, int>>("{\"bad\":1}"));

        Assert.Throws<JsonException>(() => JsonSerializer.Serialize(default(SeasonId)));
        Assert.Throws<JsonException>(() => JsonSerializer.Serialize(new Dictionary<SeasonId, int> { [default] = 1 }));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<SeasonId>("123"));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<SeasonId>("\"   \""));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Dictionary<RuleId, int>>("{\"   \":1}"));
    }

    private static void AssertJsonRoundTrip<TId>(TId original, string expectedJson)
        where TId : struct
    {
        string json = JsonSerializer.Serialize(original);
        Assert.Equal(expectedJson, json);

        TId deserialized = JsonSerializer.Deserialize<TId>(json);
        Assert.Equal(original, deserialized);
    }

    private static void AssertDictionaryKeyRoundTrip<TId>(TId key)
        where TId : notnull
    {
        Dictionary<TId, int> source = new() { [key] = 42 };
        string json = JsonSerializer.Serialize(source);
        Dictionary<TId, int>? restored = JsonSerializer.Deserialize<Dictionary<TId, int>>(json);

        Assert.NotNull(restored);
        Assert.Single(restored);
        Assert.Equal(42, restored[key]);
    }
}
