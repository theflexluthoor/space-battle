using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.Contracts.Tests;

public sealed class BattleSessionCompletedEventTests
{
    [Fact]
    public void CreateVictory_WithValidArguments_ShouldPopulateWinnerLoserAndUtcTimestamp()
    {
        SessionId sessionId = SessionId.New();
        SeasonId seasonId = SeasonId.Create("2026-S1");
        PlayerId player1 = PlayerId.New();
        PlayerId player2 = PlayerId.New();
        DateTimeOffset localTimestamp = new(2026, 11, 23, 12, 0, 0, TimeSpan.FromHours(6));

        BattleSessionCompletedEvent evt = BattleSessionCompletedEvent.CreateVictory(
            sessionId,
            seasonId,
            player1,
            player2,
            winnerId: player2,
            isRated: true,
            totalTicks: 42,
            occurredAtUtc: localTimestamp);

        Assert.NotEqual(Guid.Empty, evt.EventId);
        Assert.Equal(TimeSpan.Zero, evt.OccurredAtUtc.Offset);
        Assert.Equal(sessionId, evt.SessionId);
        Assert.Equal(seasonId, evt.SeasonId);
        Assert.Equal(BattleOutcome.Victory, evt.Outcome);
        Assert.Equal(player2, evt.WinnerId);
        Assert.Equal(player1, evt.LoserId);
        Assert.True(evt.IsRated);
        Assert.Equal(42, evt.TotalTicks);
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
    public void CreateVictory_WhenWinnerIsNotParticipant_ShouldThrowArgumentException()
    {
        Assert.Throws<ArgumentException>(() => BattleSessionCompletedEvent.CreateVictory(
            SessionId.New(),
            SeasonId.Create("2026-S1"),
            PlayerId.New(),
            PlayerId.New(),
            winnerId: PlayerId.New(),
            isRated: true,
            totalTicks: 10,
            occurredAtUtc: DateTimeOffset.UtcNow));
    }

    [Fact]
    public void CreateDraw_WhenPlayersAreIdentical_ShouldThrowArgumentException()
    {
        PlayerId samePlayer = PlayerId.New();

        Assert.Throws<ArgumentException>(() => BattleSessionCompletedEvent.CreateDraw(
            SessionId.New(),
            SeasonId.Create("2026-S1"),
            samePlayer,
            samePlayer,
            isRated: true,
            totalTicks: 5,
            occurredAtUtc: DateTimeOffset.UtcNow));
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
