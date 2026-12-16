using System.Text.Json;
using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.Contracts.Tests;

public sealed class BattleSessionCompletedEventTests
{
    private static readonly DateTimeOffset FixedUtcTimestamp = new(2026, 11, 23, 6, 0, 0, TimeSpan.Zero);

    [Fact]
    public void CreateVictory_WhenSecondPlayerWins_ShouldPopulateWinnerLoserAndUtcTimestamp()
    {
        SessionId sessionId = SessionId.New();
        SeasonId seasonId = SeasonId.Create("2026-S1");
        PlayerId player1 = PlayerId.New();
        PlayerId player2 = PlayerId.New();
        Guid explicitEventId = Guid.NewGuid();
        DateTimeOffset localTimestamp = new(2026, 11, 23, 12, 0, 0, TimeSpan.FromHours(6));

        BattleSessionCompletedEvent evt = BattleSessionCompletedEvent.CreateVictory(
            sessionId,
            seasonId,
            player1,
            player2,
            winnerId: player2,
            isRated: true,
            totalTicks: 42,
            occurredAtUtc: localTimestamp,
            eventId: explicitEventId);

        Assert.Equal(explicitEventId, evt.EventId);
        Assert.Equal(TimeSpan.Zero, evt.OccurredAtUtc.Offset);
        Assert.Equal(FixedUtcTimestamp, evt.OccurredAtUtc);
        Assert.Equal(sessionId, evt.SessionId);
        Assert.Equal(seasonId, evt.SeasonId);
        Assert.Equal(player1, evt.FirstPlayerId);
        Assert.Equal(player2, evt.SecondPlayerId);
        Assert.Equal(BattleOutcome.Victory, evt.Outcome);
        Assert.Equal(player2, evt.WinnerId);
        Assert.Equal(player1, evt.LoserId);
        Assert.True(evt.IsRated);
        Assert.Equal(42, evt.TotalTicks);
    }

    [Fact]
    public void CreateVictory_WhenFirstPlayerWins_ShouldSetSecondPlayerAsLoser()
    {
        PlayerId player1 = PlayerId.New();
        PlayerId player2 = PlayerId.New();

        BattleSessionCompletedEvent evt = BattleSessionCompletedEvent.CreateVictory(
            SessionId.New(),
            SeasonId.Create("2026-S1"),
            player1,
            player2,
            winnerId: player1,
            isRated: true,
            totalTicks: 0,
            occurredAtUtc: FixedUtcTimestamp);

        Assert.NotEqual(Guid.Empty, evt.EventId);
        Assert.Equal(player1, evt.WinnerId);
        Assert.Equal(player2, evt.LoserId);
        Assert.Equal(0, evt.TotalTicks);
    }

    [Fact]
    public void CreateDraw_WithValidArguments_ShouldHaveNullWinnerLoserAndUtcTimestamp()
    {
        Guid explicitEventId = Guid.NewGuid();
        DateTimeOffset localTimestamp = new(2026, 11, 23, 9, 0, 0, TimeSpan.FromHours(3));

        BattleSessionCompletedEvent evt = BattleSessionCompletedEvent.CreateDraw(
            SessionId.New(),
            SeasonId.Create("2026-S1"),
            PlayerId.New(),
            PlayerId.New(),
            isRated: false,
            totalTicks: 100,
            occurredAtUtc: localTimestamp,
            eventId: explicitEventId);

        Assert.Equal(explicitEventId, evt.EventId);
        Assert.Equal(TimeSpan.Zero, evt.OccurredAtUtc.Offset);
        Assert.Equal(FixedUtcTimestamp, evt.OccurredAtUtc);
        Assert.Equal(BattleOutcome.Draw, evt.Outcome);
        Assert.Null(evt.WinnerId);
        Assert.Null(evt.LoserId);
        Assert.False(evt.IsRated);
    }

    [Fact]
    public void CreateVictory_WhenWinnerIsEmptyOrNotParticipant_ShouldThrowArgumentException()
    {
        SessionId sessionId = SessionId.New();
        SeasonId seasonId = SeasonId.Create("2026-S1");
        PlayerId player1 = PlayerId.New();
        PlayerId player2 = PlayerId.New();

        Assert.Throws<ArgumentException>(() => BattleSessionCompletedEvent.CreateVictory(
            sessionId,
            seasonId,
            player1,
            player2,
            winnerId: default,
            isRated: true,
            totalTicks: 10,
            occurredAtUtc: FixedUtcTimestamp));

        Assert.Throws<ArgumentException>(() => BattleSessionCompletedEvent.CreateVictory(
            sessionId,
            seasonId,
            player1,
            player2,
            winnerId: PlayerId.New(),
            isRated: true,
            totalTicks: 10,
            occurredAtUtc: FixedUtcTimestamp));
    }

    [Fact]
    public void CreateDraw_WhenIdentifiersOrTimestampAreEmptyOrInvalid_ShouldThrowArgumentException()
    {
        SessionId sessionId = SessionId.New();
        SeasonId seasonId = SeasonId.Create("2026-S1");
        PlayerId player1 = PlayerId.New();
        PlayerId player2 = PlayerId.New();

        Assert.Throws<ArgumentException>(() => BattleSessionCompletedEvent.CreateDraw(
            default, seasonId, player1, player2, true, 5, FixedUtcTimestamp));

        Assert.Throws<ArgumentException>(() => BattleSessionCompletedEvent.CreateDraw(
            sessionId, default, player1, player2, true, 5, FixedUtcTimestamp));

        Assert.Throws<ArgumentException>(() => BattleSessionCompletedEvent.CreateDraw(
            sessionId, seasonId, default, player2, true, 5, FixedUtcTimestamp));

        Assert.Throws<ArgumentException>(() => BattleSessionCompletedEvent.CreateDraw(
            sessionId, seasonId, player1, default, true, 5, FixedUtcTimestamp));

        Assert.Throws<ArgumentException>(() => BattleSessionCompletedEvent.CreateDraw(
            sessionId, seasonId, player1, player1, true, 5, FixedUtcTimestamp));

        Assert.Throws<ArgumentException>(() => BattleSessionCompletedEvent.CreateDraw(
            sessionId, seasonId, player1, player2, true, 5, FixedUtcTimestamp, eventId: Guid.Empty));

        Assert.Throws<ArgumentException>(() => BattleSessionCompletedEvent.CreateDraw(
            sessionId, seasonId, player1, player2, true, 5, default));
    }

    [Fact]
    public void CreateDraw_WhenTicksAreNegative_ShouldThrowArgumentOutOfRangeException()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => BattleSessionCompletedEvent.CreateDraw(
            SessionId.New(),
            SeasonId.Create("2026-S1"),
            PlayerId.New(),
            PlayerId.New(),
            isRated: true,
            totalTicks: -1,
            occurredAtUtc: FixedUtcTimestamp));
    }

    [Fact]
    public void JsonRoundTrip_ForVictoryAndDraw_ShouldPreserveAllFieldsAndOmitLoserId()
    {
        PlayerId player1 = PlayerId.New();
        PlayerId player2 = PlayerId.New();

        BattleSessionCompletedEvent victory = BattleSessionCompletedEvent.CreateVictory(
            SessionId.New(),
            SeasonId.Create("2026-S1"),
            player1,
            player2,
            winnerId: player1,
            isRated: true,
            totalTicks: 27,
            occurredAtUtc: FixedUtcTimestamp,
            eventId: Guid.NewGuid());

        string victoryJson = JsonSerializer.Serialize(victory);
        Assert.DoesNotContain("LoserId", victoryJson, StringComparison.Ordinal);

        BattleSessionCompletedEvent? restoredVictory =
            JsonSerializer.Deserialize<BattleSessionCompletedEvent>(victoryJson);
        Assert.Equal(victory, restoredVictory);

        BattleSessionCompletedEvent draw = BattleSessionCompletedEvent.CreateDraw(
            SessionId.New(),
            SeasonId.Create("2026-S2"),
            player1,
            player2,
            isRated: false,
            totalTicks: 100,
            occurredAtUtc: FixedUtcTimestamp,
            eventId: Guid.NewGuid());

        string drawJson = JsonSerializer.Serialize(draw);
        BattleSessionCompletedEvent? restoredDraw =
            JsonSerializer.Deserialize<BattleSessionCompletedEvent>(drawJson);
        Assert.Equal(draw, restoredDraw);
    }

    [Fact]
    public void JsonDeserialize_WhenInvariantsViolated_ShouldThrowJsonException()
    {
        string p1 = PlayerId.New().ToString();
        string p2 = PlayerId.New().ToString();
        string session = SessionId.New().ToString();
        string eventId = Guid.NewGuid().ToString("D");
        string utc = FixedUtcTimestamp.ToString("O");

        string victoryWithoutWinner =
            $$"""{"EventId":"{{eventId}}","OccurredAtUtc":"{{utc}}","SessionId":"{{session}}","SeasonId":"2026-S1","FirstPlayerId":"{{p1}}","SecondPlayerId":"{{p2}}","Outcome":1,"WinnerId":null,"IsRated":true,"TotalTicks":10}""";

        string drawWithWinner =
            $$"""{"EventId":"{{eventId}}","OccurredAtUtc":"{{utc}}","SessionId":"{{session}}","SeasonId":"2026-S1","FirstPlayerId":"{{p1}}","SecondPlayerId":"{{p2}}","Outcome":2,"WinnerId":"{{p1}}","IsRated":true,"TotalTicks":10}""";

        string undefinedOutcome =
            $$"""{"EventId":"{{eventId}}","OccurredAtUtc":"{{utc}}","SessionId":"{{session}}","SeasonId":"2026-S1","FirstPlayerId":"{{p1}}","SecondPlayerId":"{{p2}}","Outcome":0,"WinnerId":null,"IsRated":true,"TotalTicks":10}""";

        string emptyEventId =
            $$"""{"EventId":"{{Guid.Empty:D}}","OccurredAtUtc":"{{utc}}","SessionId":"{{session}}","SeasonId":"2026-S1","FirstPlayerId":"{{p1}}","SecondPlayerId":"{{p2}}","Outcome":2,"WinnerId":null,"IsRated":true,"TotalTicks":10}""";

        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<BattleSessionCompletedEvent>(victoryWithoutWinner));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<BattleSessionCompletedEvent>(drawWithWinner));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<BattleSessionCompletedEvent>(undefinedOutcome));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<BattleSessionCompletedEvent>(emptyEventId));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<BattleSessionCompletedEvent>("{}"));
    }
}
