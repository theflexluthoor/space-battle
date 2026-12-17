using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;
using SpaceBattle.Tournament.Leaderboard;
using SpaceBattle.Tournament.Profiles;

namespace SpaceBattle.Tournament.Tests;

public sealed class SeasonLeaderboardTests
{
    private static readonly DateTimeOffset BaseUtc = new(2026, 12, 17, 18, 0, 0, TimeSpan.Zero);

    private static readonly JsonSerializerOptions IgnoreDefaultJsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
    };

    [Fact]
    public void LeaderboardModelsAndEvents_ValidateInvariantsNormalizeUtcAndRoundTripJson()
    {
        SeasonId seasonId = SeasonId.Create("2026-S1");
        PlayerId p1 = PlayerId.Parse("00000000-0000-0000-0000-000000000001");
        PlayerId p2 = PlayerId.Parse("00000000-0000-0000-0000-000000000002");
        Rating r1200 = Rating.Create(1200).Value;
        Rating r1000 = Rating.DefaultInitial;
        DateTimeOffset offsetTime = new(2026, 12, 17, 23, 0, 0, TimeSpan.FromHours(5));

        LeaderboardEntry entry1 = new(1, p1, r1200, isDeactivated: false, offsetTime);
        LeaderboardEntry entry2 = new(2, p2, r1200, isDeactivated: true, offsetTime);
        Assert.Equal(TimeSpan.Zero, entry1.LastUpdatedAtUtc.Offset);

        LeaderboardEntry restoredEntry = JsonSerializer.Deserialize<LeaderboardEntry>(
            JsonSerializer.Serialize(entry1, IgnoreDefaultJsonOptions),
            IgnoreDefaultJsonOptions)!;
        Assert.Equal(entry1, restoredEntry);

        Assert.Throws<ArgumentOutOfRangeException>(() => new LeaderboardEntry(0, p1, r1200, false, BaseUtc));
        Assert.Throws<ArgumentException>(() => new LeaderboardEntry(1, default, r1200, false, BaseUtc));
        Assert.Throws<ArgumentException>(() => new LeaderboardEntry(1, p1, default, false, BaseUtc));
        Assert.Throws<ArgumentException>(() => new LeaderboardEntry(1, p1, r1200, false, default));

        // LeaderboardSnapshot Restore invariants & JSON round-trip.
        Assert.Equal("LeaderboardSnapshot.EmptySeasonId", LeaderboardSnapshot.Restore(default, SeasonStatus.Open, 0, 0, BaseUtc, []).Error!.Code);
        Assert.Equal("LeaderboardSnapshot.InvalidStatus", LeaderboardSnapshot.Restore(seasonId, (SeasonStatus)99, 0, 0, BaseUtc, []).Error!.Code);
        Assert.Equal("LeaderboardSnapshot.NegativeVersion", LeaderboardSnapshot.Restore(seasonId, SeasonStatus.Open, -1, 0, BaseUtc, []).Error!.Code);
        Assert.Equal("LeaderboardSnapshot.InvalidTimestamp", LeaderboardSnapshot.Restore(seasonId, SeasonStatus.Open, 0, 0, default, []).Error!.Code);
        Assert.Equal("LeaderboardSnapshot.MissingEntries", LeaderboardSnapshot.Restore(seasonId, SeasonStatus.Open, 0, 0, BaseUtc, null).Error!.Code);
        Assert.Equal("LeaderboardSnapshot.InvalidTotalPlayers", LeaderboardSnapshot.Restore(seasonId, SeasonStatus.Open, 0, 0, BaseUtc, [entry1]).Error!.Code);
        Assert.Equal("Leaderboard.NullEntry", LeaderboardSnapshot.Restore(seasonId, SeasonStatus.Open, 1, 1, BaseUtc, [null!]).Error!.Code);
        Assert.Equal("Leaderboard.NonContiguousRank", LeaderboardSnapshot.Restore(seasonId, SeasonStatus.Open, 1, 1, BaseUtc, [new LeaderboardEntry(2, p1, r1200, false, BaseUtc)]).Error!.Code);
        Assert.Equal("Leaderboard.DuplicatePlayer", LeaderboardSnapshot.Restore(seasonId, SeasonStatus.Open, 1, 2, BaseUtc, [entry1, new LeaderboardEntry(2, p1, r1000, false, BaseUtc)]).Error!.Code);
        Assert.Equal("Leaderboard.InvalidOrdering", LeaderboardSnapshot.Restore(seasonId, SeasonStatus.Open, 1, 2, BaseUtc, [new LeaderboardEntry(1, p1, r1000, false, BaseUtc), new LeaderboardEntry(2, p2, r1200, false, BaseUtc)]).Error!.Code);
        Assert.Equal("Leaderboard.InvalidOrdering", LeaderboardSnapshot.Restore(seasonId, SeasonStatus.Open, 1, 2, BaseUtc, [new LeaderboardEntry(1, p2, r1200, false, BaseUtc), new LeaderboardEntry(2, p1, r1200, false, BaseUtc)]).Error!.Code);

        LeaderboardSnapshot snapshot = LeaderboardSnapshot.Restore(seasonId, SeasonStatus.Open, 0, 2, offsetTime, [entry1, entry2]).Value;
        LeaderboardSnapshot restoredSnapshot = JsonSerializer.Deserialize<LeaderboardSnapshot>(
            JsonSerializer.Serialize(snapshot, IgnoreDefaultJsonOptions),
            IgnoreDefaultJsonOptions)!;
        Assert.Equal(snapshot.SeasonId, restoredSnapshot.SeasonId);
        Assert.Equal(snapshot.Status, restoredSnapshot.Status);
        Assert.Equal(snapshot.Version, restoredSnapshot.Version);
        Assert.Equal(snapshot.TotalPlayers, restoredSnapshot.TotalPlayers);
        Assert.Equal(snapshot.CapturedAtUtc, restoredSnapshot.CapturedAtUtc);
        Assert.Equal<LeaderboardEntry>(snapshot.Entries, restoredSnapshot.Entries);

        string badSnapshotJson = """
            {
              "SeasonId": "2026-S1",
              "Status": 99,
              "Version": 0,
              "TotalPlayers": 0,
              "CapturedAtUtc": "2026-12-17T18:00:00Z",
              "Entries": []
            }
            """;
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<LeaderboardSnapshot>(badSnapshotJson, IgnoreDefaultJsonOptions));

        // SeasonFinalStandings Restore invariants & JSON round-trip.
        Assert.Equal("SeasonFinalStandings.EmptySeasonId", SeasonFinalStandings.Restore(default, 1, BaseUtc, []).Error!.Code);
        Assert.Equal("SeasonFinalStandings.InvalidFinalVersion", SeasonFinalStandings.Restore(seasonId, 0, BaseUtc, []).Error!.Code);
        Assert.Equal("SeasonFinalStandings.InvalidTimestamp", SeasonFinalStandings.Restore(seasonId, 1, default, []).Error!.Code);
        Assert.Equal("SeasonFinalStandings.MissingStandings", SeasonFinalStandings.Restore(seasonId, 1, BaseUtc, null).Error!.Code);
        Assert.Equal("Leaderboard.NullEntry", SeasonFinalStandings.Restore(seasonId, 1, BaseUtc, [null!]).Error!.Code);

        SeasonFinalStandings standings = SeasonFinalStandings.Restore(seasonId, 5, offsetTime, [entry1, entry2]).Value;
        Assert.Equal(2, standings.TotalPlayers);
        Assert.Equal(1, standings.DeactivatedPlayersCount);

        SeasonFinalStandings restoredStandings = JsonSerializer.Deserialize<SeasonFinalStandings>(
            JsonSerializer.Serialize(standings, IgnoreDefaultJsonOptions),
            IgnoreDefaultJsonOptions)!;
        Assert.Equal(standings.SeasonId, restoredStandings.SeasonId);
        Assert.Equal(standings.FinalVersion, restoredStandings.FinalVersion);
        Assert.Equal(standings.ClosedAtUtc, restoredStandings.ClosedAtUtc);
        Assert.Equal(standings.TotalPlayers, restoredStandings.TotalPlayers);
        Assert.Equal(standings.DeactivatedPlayersCount, restoredStandings.DeactivatedPlayersCount);
        Assert.Equal<LeaderboardEntry>(standings.Standings, restoredStandings.Standings);

        string badStandingsJson = """
            {
              "SeasonId": "2026-S1",
              "FinalVersion": 0,
              "ClosedAtUtc": "2026-12-17T18:00:00Z",
              "Standings": []
            }
            """;
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<SeasonFinalStandings>(badStandingsJson, IgnoreDefaultJsonOptions));

        // Domain events validation & JSON round-trip.
        LeaderboardRecalculatedEvent recalculatedEvent = new(Guid.NewGuid(), offsetTime, seasonId, 1, p1, r1200, 1, 1, isDeactivated: false);
        Assert.Equal(TimeSpan.Zero, recalculatedEvent.OccurredAtUtc.Offset);
        LeaderboardRecalculatedEvent restoredRecalc = JsonSerializer.Deserialize<LeaderboardRecalculatedEvent>(
            JsonSerializer.Serialize(recalculatedEvent, IgnoreDefaultJsonOptions),
            IgnoreDefaultJsonOptions)!;
        Assert.Equal(recalculatedEvent, restoredRecalc);

        Assert.Throws<ArgumentException>(() => new LeaderboardRecalculatedEvent(Guid.Empty, BaseUtc, seasonId, 1, p1, r1200, 1, 1, false));
        Assert.Throws<ArgumentException>(() => new LeaderboardRecalculatedEvent(Guid.NewGuid(), default, seasonId, 1, p1, r1200, 1, 1, false));
        Assert.Throws<ArgumentException>(() => new LeaderboardRecalculatedEvent(Guid.NewGuid(), BaseUtc, default, 1, p1, r1200, 1, 1, false));
        Assert.Throws<ArgumentOutOfRangeException>(() => new LeaderboardRecalculatedEvent(Guid.NewGuid(), BaseUtc, seasonId, 0, p1, r1200, 1, 1, false));
        Assert.Throws<ArgumentException>(() => new LeaderboardRecalculatedEvent(Guid.NewGuid(), BaseUtc, seasonId, 1, default, r1200, 1, 1, false));
        Assert.Throws<ArgumentException>(() => new LeaderboardRecalculatedEvent(Guid.NewGuid(), BaseUtc, seasonId, 1, p1, default, 1, 1, false));
        Assert.Throws<ArgumentOutOfRangeException>(() => new LeaderboardRecalculatedEvent(Guid.NewGuid(), BaseUtc, seasonId, 1, p1, r1200, 0, 1, false));
        Assert.Throws<ArgumentOutOfRangeException>(() => new LeaderboardRecalculatedEvent(Guid.NewGuid(), BaseUtc, seasonId, 1, p1, r1200, 2, 1, false));

        SeasonClosedEvent emptyClosedEvent = new(Guid.NewGuid(), offsetTime, seasonId, 1, totalPlayers: 0, championPlayerId: null, championRating: null);
        Assert.Equal(TimeSpan.Zero, emptyClosedEvent.OccurredAtUtc.Offset);
        SeasonClosedEvent restoredEmptyClosed = JsonSerializer.Deserialize<SeasonClosedEvent>(
            JsonSerializer.Serialize(emptyClosedEvent, IgnoreDefaultJsonOptions),
            IgnoreDefaultJsonOptions)!;
        Assert.Equal(emptyClosedEvent, restoredEmptyClosed);

        SeasonClosedEvent populatedClosedEvent = new(Guid.NewGuid(), offsetTime, seasonId, 10, totalPlayers: 2, championPlayerId: p1, championRating: r1200);
        SeasonClosedEvent restoredPopulatedClosed = JsonSerializer.Deserialize<SeasonClosedEvent>(
            JsonSerializer.Serialize(populatedClosedEvent, IgnoreDefaultJsonOptions),
            IgnoreDefaultJsonOptions)!;
        Assert.Equal(populatedClosedEvent, restoredPopulatedClosed);

        Assert.Throws<ArgumentException>(() => new SeasonClosedEvent(Guid.Empty, BaseUtc, seasonId, 1, 0, null, null));
        Assert.Throws<ArgumentException>(() => new SeasonClosedEvent(Guid.NewGuid(), default, seasonId, 1, 0, null, null));
        Assert.Throws<ArgumentException>(() => new SeasonClosedEvent(Guid.NewGuid(), BaseUtc, default, 1, 0, null, null));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SeasonClosedEvent(Guid.NewGuid(), BaseUtc, seasonId, 0, 0, null, null));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SeasonClosedEvent(Guid.NewGuid(), BaseUtc, seasonId, 1, -1, null, null));
        Assert.Throws<ArgumentException>(() => new SeasonClosedEvent(Guid.NewGuid(), BaseUtc, seasonId, 1, 0, p1, null));
        Assert.Throws<ArgumentException>(() => new SeasonClosedEvent(Guid.NewGuid(), BaseUtc, seasonId, 1, 0, null, r1200));
        Assert.Throws<ArgumentException>(() => new SeasonClosedEvent(Guid.NewGuid(), BaseUtc, seasonId, 1, 1, null, r1200));
        Assert.Throws<ArgumentException>(() => new SeasonClosedEvent(Guid.NewGuid(), BaseUtc, seasonId, 1, 1, default(PlayerId), r1200));
        Assert.Throws<ArgumentException>(() => new SeasonClosedEvent(Guid.NewGuid(), BaseUtc, seasonId, 1, 1, p1, null));
        Assert.Throws<ArgumentException>(() => new SeasonClosedEvent(Guid.NewGuid(), BaseUtc, seasonId, 1, 1, p1, default(Rating)));
    }

    [Fact]
    public void SeasonLeaderboard_EnforcesDeterministicRankingTop100TruncationDeactivationAndClosure()
    {
        SeasonId seasonId = SeasonId.Create("2026-S1");

        Assert.Equal("SeasonLeaderboard.EmptySeasonId", SeasonLeaderboard.Create(default, BaseUtc).Error!.Code);
        Assert.Equal("SeasonLeaderboard.InvalidTimestamp", SeasonLeaderboard.Create(seasonId, default).Error!.Code);

        SeasonLeaderboard leaderboard = SeasonLeaderboard.Create(seasonId, BaseUtc).Value;
        Assert.Equal(seasonId, leaderboard.SeasonId);
        Assert.Equal(BaseUtc, leaderboard.OpenedAtUtc);
        Assert.Equal(SeasonStatus.Open, leaderboard.Status);
        Assert.Equal(0, leaderboard.Version);
        Assert.Null(leaderboard.GetFinalStandings());
        Assert.Empty(leaderboard.DomainEvents);
        Assert.Empty(leaderboard.DrainDomainEvents());
        Assert.Throws<ArgumentOutOfRangeException>(() => leaderboard.GetTop(0));
        Assert.Throws<ArgumentException>(() => leaderboard.FindPlayerEntry(default));

        PlayerId p1 = PlayerId.Parse("00000000-0000-0000-0000-000000000001");
        PlayerId p2 = PlayerId.Parse("00000000-0000-0000-0000-000000000002");
        PlayerId p3 = PlayerId.Parse("00000000-0000-0000-0000-000000000003");
        Rating r1200 = Rating.Create(1200).Value;
        Rating r1500 = Rating.Create(1500).Value;

        // Input validation guards.
        Assert.Equal("SeasonLeaderboard.EmptyPlayerId", leaderboard.UpsertPlayerRating(default, r1200, BaseUtc).Error!.Code);
        Assert.Equal("SeasonLeaderboard.InvalidRating", leaderboard.UpsertPlayerRating(p1, default, BaseUtc).Error!.Code);
        Assert.Equal("SeasonLeaderboard.InvalidTimestamp", leaderboard.UpsertPlayerRating(p1, r1200, default).Error!.Code);
        Assert.Equal("SeasonLeaderboard.EmptyEventId", leaderboard.UpsertPlayerRating(p1, r1200, BaseUtc, Guid.Empty).Error!.Code);
        Assert.Equal("SeasonLeaderboard.EmptyPlayerId", leaderboard.FreezeDeactivatedPlayer(default, r1200, BaseUtc).Error!.Code);

        // Tie-breaker ordering: same rating 1200 -> lower PlayerId ranks higher.
        Assert.True(leaderboard.UpsertPlayerRating(p2, r1200, BaseUtc.AddMinutes(1), Guid.NewGuid()).IsSuccess);
        Assert.True(leaderboard.UpsertPlayerRating(p1, r1200, BaseUtc.AddMinutes(2)).IsSuccess);
        Assert.True(leaderboard.UpsertPlayerRating(p3, r1500, BaseUtc.AddMinutes(3)).IsSuccess);

        ImmutableArray<LeaderboardEntry> top2 = leaderboard.GetTop(2);
        Assert.Equal(2, top2.Length);
        Assert.Equal(p3, top2[0].PlayerId);
        Assert.Equal(1, top2[0].Rank);
        Assert.Equal(p1, top2[1].PlayerId);
        Assert.Equal(2, top2[1].Rank);

        ImmutableArray<LeaderboardEntry> all3 = leaderboard.GetTop(50);
        Assert.Equal([p3, p1, p2], all3.Select(static e => e.PlayerId).ToArray());
        Assert.Equal(3, leaderboard.FindPlayerEntry(p2)!.Rank);
        Assert.Null(leaderboard.FindPlayerEntry(PlayerId.New()));

        // Freezing deactivated player preserves frozen rating and rejects subsequent rating updates or duplicate freeze.
        DomainResult<LeaderboardRecalculatedEvent> frozenResult = leaderboard.FreezeDeactivatedPlayer(p2, Rating.Create(1300).Value, BaseUtc.AddMinutes(4));
        Assert.True(frozenResult.IsSuccess);
        Assert.True(frozenResult.Value.IsDeactivated);
        Assert.Equal(2, frozenResult.Value.NewRank);

        Assert.Equal("SeasonLeaderboard.PlayerRatingFrozen", leaderboard.UpsertPlayerRating(p2, r1500, BaseUtc.AddMinutes(5)).Error!.Code);
        Assert.Equal("SeasonLeaderboard.PlayerAlreadyDeactivated", leaderboard.FreezeDeactivatedPlayer(p2, r1500, BaseUtc.AddMinutes(5)).Error!.Code);

        // Top-100 truncation when more than 100 players participate.
        for (int index = 4; index <= 105; index++)
        {
            PlayerId extraPlayer = PlayerId.New();
            Assert.True(leaderboard.UpsertPlayerRating(extraPlayer, Rating.Create(1000 + index).Value, BaseUtc.AddMinutes(5)).IsSuccess);
        }

        LeaderboardSnapshot top100 = leaderboard.GetTop100Snapshot();
        Assert.Equal(ISeasonLeaderboard.TopLeaderboardLimit, top100.Entries.Length);
        Assert.Equal(105, top100.TotalPlayers);
        Assert.Equal(105, leaderboard.GetAllEntries().Length);
        Assert.NotEmpty(leaderboard.DomainEvents);
        Assert.NotEmpty(leaderboard.DrainDomainEvents());
        Assert.Empty(leaderboard.DomainEvents);

        // CloseSeason validation guards.
        Assert.Equal("SeasonLeaderboard.EmptySeasonId", leaderboard.CloseSeason(default, BaseUtc.AddMinutes(10)).Error!.Code);
        Assert.Equal("SeasonLeaderboard.InvalidTimestamp", leaderboard.CloseSeason(seasonId, default).Error!.Code);
        Assert.Equal("SeasonLeaderboard.EmptyEventId", leaderboard.CloseSeason(seasonId, BaseUtc.AddMinutes(10), Guid.Empty).Error!.Code);
        Assert.Equal("SeasonLeaderboard.SeasonMismatch", leaderboard.CloseSeason(SeasonId.Create("2026-S2"), BaseUtc.AddMinutes(10)).Error!.Code);

        // Close populated season -> Closed state, immutable SeasonFinalStandings, SeasonClosedEvent.
        DomainResult<SeasonFinalStandings> closedResult = leaderboard.CloseSeason(seasonId, BaseUtc.AddMinutes(10), Guid.NewGuid());
        Assert.True(closedResult.IsSuccess);
        Assert.Equal(SeasonStatus.Closed, leaderboard.Status);
        Assert.Same(closedResult.Value, leaderboard.GetFinalStandings());
        Assert.Equal(105, closedResult.Value.TotalPlayers);
        Assert.Equal(1, closedResult.Value.DeactivatedPlayersCount);
        Assert.Equal(SeasonStatus.Closed, leaderboard.GetTop100Snapshot().Status);

        IReadOnlyList<Contracts.Events.IDomainEvent> closureEvents = leaderboard.DrainDomainEvents();
        SeasonClosedEvent seasonClosedEvent = Assert.IsType<SeasonClosedEvent>(Assert.Single(closureEvents));
        Assert.Equal(p3, seasonClosedEvent.ChampionPlayerId);
        Assert.Equal(r1500, seasonClosedEvent.ChampionRating);

        // Closed season strictly rejects further mutations and duplicate closure.
        Assert.Equal("SeasonLeaderboard.SeasonClosed", leaderboard.UpsertPlayerRating(p1, r1500, BaseUtc.AddMinutes(11)).Error!.Code);
        Assert.Equal("SeasonLeaderboard.SeasonClosed", leaderboard.FreezeDeactivatedPlayer(p1, r1200, BaseUtc.AddMinutes(11)).Error!.Code);
        Assert.Equal("SeasonLeaderboard.AlreadyClosed", leaderboard.CloseSeason(seasonId, BaseUtc.AddMinutes(11)).Error!.Code);

        // Closing an empty season produces null ChampionPlayerId / ChampionRating.
        SeasonLeaderboard emptyLeaderboard = SeasonLeaderboard.Create(SeasonId.Create("2026-S2"), BaseUtc).Value;
        DomainResult<SeasonFinalStandings> emptyClosure = emptyLeaderboard.CloseSeason(SeasonId.Create("2026-S2"), BaseUtc.AddMinutes(1));
        Assert.True(emptyClosure.IsSuccess);
        Assert.Equal(0, emptyClosure.Value.TotalPlayers);
        SeasonClosedEvent emptyEvent = Assert.IsType<SeasonClosedEvent>(Assert.Single(emptyLeaderboard.DrainDomainEvents()));
        Assert.Null(emptyEvent.ChampionPlayerId);
        Assert.Null(emptyEvent.ChampionRating);
    }
}
