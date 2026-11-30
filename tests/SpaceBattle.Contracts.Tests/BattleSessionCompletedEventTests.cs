using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.Contracts.Tests;

public sealed class BattleSessionCompletedEventTests
{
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
            totalTicks: 15,
            occurredAtUtc: DateTimeOffset.UtcNow);

        Assert.NotEqual(Guid.Empty, evt.EventId);
        Assert.Equal(player1, evt.WinnerId);
        Assert.Equal(player2, evt.LoserId);
    }

    [Fact]
    public void CreateDraw_WithValidArguments_ShouldHaveNullWinnerAndLoser()
    {
        BattleSessionCompletedEvent evt = BattleSessionCompletedEvent.CreateDraw(
            SessionId.New(),
            SeasonId.Create("2026-S1"),
            PlayerId.New(),
            PlayerId.New(),
            isRated: false,
            totalTicks: 100,
            occurredAtUtc: DateTimeOffset.UtcNow);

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
            occurredAtUtc: DateTimeOffset.UtcNow));

        Assert.Throws<ArgumentException>(() => BattleSessionCompletedEvent.CreateVictory(
            sessionId,
            seasonId,
            player1,
            player2,
            winnerId: PlayerId.New(),
            isRated: true,
            totalTicks: 10,
            occurredAtUtc: DateTimeOffset.UtcNow));
    }

    [Fact]
    public void CreateDraw_WhenIdentifiersAreEmptyOrInvalid_ShouldThrowArgumentException()
    {
        SessionId sessionId = SessionId.New();
        SeasonId seasonId = SeasonId.Create("2026-S1");
        PlayerId player1 = PlayerId.New();
        PlayerId player2 = PlayerId.New();

        Assert.Throws<ArgumentException>(() => BattleSessionCompletedEvent.CreateDraw(
            default, seasonId, player1, player2, true, 5, DateTimeOffset.UtcNow));

        Assert.Throws<ArgumentException>(() => BattleSessionCompletedEvent.CreateDraw(
            sessionId, default, player1, player2, true, 5, DateTimeOffset.UtcNow));

        Assert.Throws<ArgumentException>(() => BattleSessionCompletedEvent.CreateDraw(
            sessionId, seasonId, default, player2, true, 5, DateTimeOffset.UtcNow));

        Assert.Throws<ArgumentException>(() => BattleSessionCompletedEvent.CreateDraw(
            sessionId, seasonId, player1, default, true, 5, DateTimeOffset.UtcNow));

        Assert.Throws<ArgumentException>(() => BattleSessionCompletedEvent.CreateDraw(
            sessionId, seasonId, player1, player1, true, 5, DateTimeOffset.UtcNow));

        Assert.Throws<ArgumentException>(() => BattleSessionCompletedEvent.CreateDraw(
            sessionId, seasonId, player1, player2, true, 5, DateTimeOffset.UtcNow, eventId: Guid.Empty));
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
            occurredAtUtc: DateTimeOffset.UtcNow));
    }
}
