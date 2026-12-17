using System.Text.Json;
using System.Text.Json.Serialization;

using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;
using SpaceBattle.Tournament.Profiles;

namespace SpaceBattle.Tournament.Tests;

public sealed class PlayerProfileAndRatingTests
{
    private static readonly DateTimeOffset BaseUtc = new(2026, 12, 17, 10, 0, 0, TimeSpan.Zero);

    private static readonly JsonSerializerOptions DefaultJsonOptions = new();

    private static readonly JsonSerializerOptions IgnoreDefaultJsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
    };

    [Fact]
    public void Rating_EnforcesLowerBoundClampingOverflowGuardsComparisonsAndJsonRoundTrip()
    {
        DomainResult<Rating> belowMin = Rating.Create(99);
        Assert.True(belowMin.IsFailure);
        Assert.Equal("Rating.BelowMinimum", belowMin.Error.Code);

        DomainResult<Rating> exactMin = Rating.Create(100);
        Assert.True(exactMin.IsSuccess);
        Assert.True(exactMin.Value.IsInitialized);
        Assert.Equal(100, exactMin.Value.Value);
        Assert.Equal("100", exactMin.Value.ToString());

        Assert.Equal(100, Rating.CreateClamped(-500).Value);
        Assert.Equal(1450, Rating.CreateClamped(1450).Value);
        Assert.Equal(1000, Rating.DefaultInitial.Value);

        Rating clampedDown = Rating.Create(110).Value.ApplyDelta(-50);
        Assert.Equal(100, clampedDown.Value);

        Rating saturatedUp = Rating.Create(int.MaxValue - 5).Value.ApplyDelta(100);
        Assert.Equal(int.MaxValue, saturatedUp.Value);

        Rating normal = Rating.DefaultInitial.ApplyDelta(25);
        Assert.Equal(1025, normal.Value);

        Rating uninitialized = default;
        Assert.False(uninitialized.IsInitialized);
        Assert.Throws<InvalidOperationException>(() => uninitialized.ApplyDelta(10));

        Rating sameExactMin = Rating.Create(100).Value;
        Rating sameNormal = Rating.Create(1025).Value;
        Assert.True(exactMin.Value < normal);
        Assert.True(exactMin.Value <= normal);
        Assert.True(exactMin.Value <= sameExactMin);
        Assert.True(normal > exactMin.Value);
        Assert.True(normal >= exactMin.Value);
        Assert.True(normal >= sameNormal);
        Assert.False(normal < exactMin.Value);
        Assert.False(exactMin.Value > normal);

        string json = JsonSerializer.Serialize(normal, IgnoreDefaultJsonOptions);
        Assert.Equal("1025", json);
        Rating restored = JsonSerializer.Deserialize<Rating>(json, IgnoreDefaultJsonOptions);
        Assert.Equal(normal, restored);

        Assert.Throws<JsonException>(() => JsonSerializer.Serialize(uninitialized, DefaultJsonOptions));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Rating>("\"1200\"", DefaultJsonOptions));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Rating>("12.5", DefaultJsonOptions));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Rating>("99", DefaultJsonOptions));
    }

    [Fact]
    public void PlayerRatedMatchEntryAndEvents_ValidateInvariantsNormalizeUtcAndRoundTripJson()
    {
        PlayerId playerId = PlayerId.New();
        PlayerId opponentId = PlayerId.New();
        SessionId sessionId = SessionId.New();
        SeasonId seasonId = SeasonId.Create("2026-S1");
        Rating before = Rating.DefaultInitial;
        Rating after = Rating.Create(1016).Value;
        DateTimeOffset offsetTimestamp = new(2026, 12, 17, 15, 0, 0, TimeSpan.FromHours(5));

        PlayerRatedMatchEntry entry = new(
            sessionId,
            seasonId,
            opponentId,
            PlayerMatchOutcome.Draw,
            before,
            before,
            rawDelta: 0,
            antiWinTradingMultiplier: 0.0,
            totalTicks: 0,
            offsetTimestamp);

        Assert.Equal(0, entry.AppliedDelta);
        Assert.Equal(TimeSpan.Zero, entry.OccurredAtUtc.Offset);

        string entryJson = JsonSerializer.Serialize(entry, IgnoreDefaultJsonOptions);
        PlayerRatedMatchEntry restoredEntry = JsonSerializer.Deserialize<PlayerRatedMatchEntry>(entryJson, IgnoreDefaultJsonOptions)!;
        Assert.Equal(entry, restoredEntry);

        Assert.Throws<ArgumentException>(() => new PlayerRatedMatchEntry(default, seasonId, opponentId, PlayerMatchOutcome.Win, before, after, 16, 1.0, 20, BaseUtc));
        Assert.Throws<ArgumentException>(() => new PlayerRatedMatchEntry(sessionId, default, opponentId, PlayerMatchOutcome.Win, before, after, 16, 1.0, 20, BaseUtc));
        Assert.Throws<ArgumentException>(() => new PlayerRatedMatchEntry(sessionId, seasonId, default, PlayerMatchOutcome.Win, before, after, 16, 1.0, 20, BaseUtc));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PlayerRatedMatchEntry(sessionId, seasonId, opponentId, (PlayerMatchOutcome)99, before, after, 16, 1.0, 20, BaseUtc));
        Assert.Throws<ArgumentException>(() => new PlayerRatedMatchEntry(sessionId, seasonId, opponentId, PlayerMatchOutcome.Win, default, after, 16, 1.0, 20, BaseUtc));
        Assert.Throws<ArgumentException>(() => new PlayerRatedMatchEntry(sessionId, seasonId, opponentId, PlayerMatchOutcome.Win, before, default, 16, 1.0, 20, BaseUtc));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PlayerRatedMatchEntry(sessionId, seasonId, opponentId, PlayerMatchOutcome.Win, before, after, 16, double.NaN, 20, BaseUtc));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PlayerRatedMatchEntry(sessionId, seasonId, opponentId, PlayerMatchOutcome.Win, before, after, 16, -0.1, 20, BaseUtc));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PlayerRatedMatchEntry(sessionId, seasonId, opponentId, PlayerMatchOutcome.Win, before, after, 16, 1.1, 20, BaseUtc));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PlayerRatedMatchEntry(sessionId, seasonId, opponentId, PlayerMatchOutcome.Win, before, after, 16, 1.0, -1, BaseUtc));
        Assert.Throws<ArgumentException>(() => new PlayerRatedMatchEntry(sessionId, seasonId, opponentId, PlayerMatchOutcome.Win, before, after, 16, 1.0, 20, default));

        PlayerRatingUpdatedEvent ratingEvent = new(
            Guid.NewGuid(),
            offsetTimestamp,
            playerId,
            opponentId,
            sessionId,
            seasonId,
            PlayerMatchOutcome.Win,
            before,
            after,
            rawDelta: 0,
            antiWinTradingMultiplier: 0.0);
        Assert.Equal(16, ratingEvent.AppliedDelta);
        Assert.Equal(TimeSpan.Zero, ratingEvent.OccurredAtUtc.Offset);

        PlayerRatingUpdatedEvent restoredRatingEvent = JsonSerializer.Deserialize<PlayerRatingUpdatedEvent>(
            JsonSerializer.Serialize(ratingEvent, IgnoreDefaultJsonOptions),
            IgnoreDefaultJsonOptions)!;
        Assert.Equal(ratingEvent, restoredRatingEvent);

        Assert.Throws<ArgumentException>(() => new PlayerRatingUpdatedEvent(Guid.Empty, BaseUtc, playerId, opponentId, sessionId, seasonId, PlayerMatchOutcome.Win, before, after, 16, 1.0));
        Assert.Throws<ArgumentException>(() => new PlayerRatingUpdatedEvent(Guid.NewGuid(), default, playerId, opponentId, sessionId, seasonId, PlayerMatchOutcome.Win, before, after, 16, 1.0));
        Assert.Throws<ArgumentException>(() => new PlayerRatingUpdatedEvent(Guid.NewGuid(), BaseUtc, default, opponentId, sessionId, seasonId, PlayerMatchOutcome.Win, before, after, 16, 1.0));
        Assert.Throws<ArgumentException>(() => new PlayerRatingUpdatedEvent(Guid.NewGuid(), BaseUtc, playerId, default, sessionId, seasonId, PlayerMatchOutcome.Win, before, after, 16, 1.0));
        Assert.Throws<ArgumentException>(() => new PlayerRatingUpdatedEvent(Guid.NewGuid(), BaseUtc, playerId, playerId, sessionId, seasonId, PlayerMatchOutcome.Win, before, after, 16, 1.0));
        Assert.Throws<ArgumentException>(() => new PlayerRatingUpdatedEvent(Guid.NewGuid(), BaseUtc, playerId, opponentId, default, seasonId, PlayerMatchOutcome.Win, before, after, 16, 1.0));
        Assert.Throws<ArgumentException>(() => new PlayerRatingUpdatedEvent(Guid.NewGuid(), BaseUtc, playerId, opponentId, sessionId, default, PlayerMatchOutcome.Win, before, after, 16, 1.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PlayerRatingUpdatedEvent(Guid.NewGuid(), BaseUtc, playerId, opponentId, sessionId, seasonId, (PlayerMatchOutcome)0, before, after, 16, 1.0));
        Assert.Throws<ArgumentException>(() => new PlayerRatingUpdatedEvent(Guid.NewGuid(), BaseUtc, playerId, opponentId, sessionId, seasonId, PlayerMatchOutcome.Win, default, after, 16, 1.0));
        Assert.Throws<ArgumentException>(() => new PlayerRatingUpdatedEvent(Guid.NewGuid(), BaseUtc, playerId, opponentId, sessionId, seasonId, PlayerMatchOutcome.Win, before, default, 16, 1.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PlayerRatingUpdatedEvent(Guid.NewGuid(), BaseUtc, playerId, opponentId, sessionId, seasonId, PlayerMatchOutcome.Win, before, after, 16, double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PlayerRatingUpdatedEvent(Guid.NewGuid(), BaseUtc, playerId, opponentId, sessionId, seasonId, PlayerMatchOutcome.Win, before, after, 16, -0.01));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PlayerRatingUpdatedEvent(Guid.NewGuid(), BaseUtc, playerId, opponentId, sessionId, seasonId, PlayerMatchOutcome.Win, before, after, 16, 1.01));

        DeactivationRequestedEvent deactivationRequestedEvent = new(Guid.NewGuid(), offsetTimestamp, playerId, hasActiveBattle: false, before);
        Assert.Equal(TimeSpan.Zero, deactivationRequestedEvent.OccurredAtUtc.Offset);
        DeactivationRequestedEvent restoredDeactivationRequested = JsonSerializer.Deserialize<DeactivationRequestedEvent>(
            JsonSerializer.Serialize(deactivationRequestedEvent, IgnoreDefaultJsonOptions),
            IgnoreDefaultJsonOptions)!;
        Assert.Equal(deactivationRequestedEvent, restoredDeactivationRequested);

        Assert.Throws<ArgumentException>(() => new DeactivationRequestedEvent(Guid.Empty, BaseUtc, playerId, true, before));
        Assert.Throws<ArgumentException>(() => new DeactivationRequestedEvent(Guid.NewGuid(), default, playerId, true, before));
        Assert.Throws<ArgumentException>(() => new DeactivationRequestedEvent(Guid.NewGuid(), BaseUtc, default, true, before));
        Assert.Throws<ArgumentException>(() => new DeactivationRequestedEvent(Guid.NewGuid(), BaseUtc, playerId, true, default));

        PlayerProfileDeactivatedEvent deactivatedEvent = new(Guid.NewGuid(), offsetTimestamp, playerId, after);
        Assert.Equal(TimeSpan.Zero, deactivatedEvent.OccurredAtUtc.Offset);
        PlayerProfileDeactivatedEvent restoredDeactivated = JsonSerializer.Deserialize<PlayerProfileDeactivatedEvent>(
            JsonSerializer.Serialize(deactivatedEvent, IgnoreDefaultJsonOptions),
            IgnoreDefaultJsonOptions)!;
        Assert.Equal(deactivatedEvent, restoredDeactivated);

        Assert.Throws<ArgumentException>(() => new PlayerProfileDeactivatedEvent(Guid.Empty, BaseUtc, playerId, after));
        Assert.Throws<ArgumentException>(() => new PlayerProfileDeactivatedEvent(Guid.NewGuid(), default, playerId, after));
        Assert.Throws<ArgumentException>(() => new PlayerProfileDeactivatedEvent(Guid.NewGuid(), BaseUtc, default, after));
        Assert.Throws<ArgumentException>(() => new PlayerProfileDeactivatedEvent(Guid.NewGuid(), BaseUtc, playerId, default));
    }

    [Fact]
    public void PlayerProfile_PolymorphicStateTransitionsAndFrozenRatingWorkCorrectly()
    {
        PlayerId playerId = PlayerId.New();
        PlayerId opponentId = PlayerId.New();
        SeasonId seasonId = SeasonId.Create("2026-S1");

        Assert.True(PlayerProfile.Create(default, BaseUtc).IsFailure);
        Assert.True(PlayerProfile.Create(playerId, default).IsFailure);
        Assert.True(PlayerProfile.Create(playerId, BaseUtc, default(Rating)).IsFailure);

        PlayerProfile profile = PlayerProfile.Create(playerId, BaseUtc, Rating.Create(110).Value).Value;
        Assert.Equal(PlayerProfileStatus.Active, profile.Status);
        Assert.False(profile.IsDeactivated);
        Assert.Empty(profile.DomainEvents);
        Assert.Empty(profile.DrainDomainEvents());
        Assert.False(profile.HasProcessedSession(default));

        // Cannot complete pending deactivation while Active.
        Assert.Equal(
            "PlayerProfile.DeactivationNotRequested",
            profile.CompletePendingDeactivation(hasActiveBattle: false, BaseUtc.AddMinutes(1)).Error!.Code);

        // Apply loss clamping at 100.
        SessionId session1 = SessionId.New();
        DomainResult<PlayerRatingUpdatedEvent> firstMatch = profile.ApplyRatedMatch(
            session1,
            seasonId,
            opponentId,
            PlayerMatchOutcome.Loss,
            rawDelta: -40,
            antiWinTradingMultiplier: 1.0,
            totalTicks: 25,
            BaseUtc.AddMinutes(1),
            Guid.NewGuid());
        Assert.True(firstMatch.IsSuccess);
        Assert.Equal(100, profile.CurrentRating.Value);
        Assert.True(profile.HasProcessedSession(session1));
        Assert.Single(profile.DomainEvents);

        // Duplicate session rejected inside aggregate.
        Assert.Equal(
            "PlayerProfile.DuplicateSession",
            profile.ApplyRatedMatch(session1, seasonId, opponentId, PlayerMatchOutcome.Win, 16, 1.0, 20, BaseUtc.AddMinutes(2)).Error!.Code);

        // Request deactivation while active battle is running -> DeactivationRequested.
        Assert.True(profile.RequestDeactivation(hasActiveBattle: true, BaseUtc.AddMinutes(2)).IsSuccess);
        Assert.Equal(PlayerProfileStatus.DeactivationRequested, profile.Status);
        Assert.Null(profile.FrozenRating);
        Assert.Equal(BaseUtc.AddMinutes(2), profile.DeactivationRequestedAtUtc);

        // Duplicate request while active battle still running fails.
        Assert.Equal(
            "PlayerProfile.DeactivationAlreadyRequested",
            profile.RequestDeactivation(hasActiveBattle: true, BaseUtc.AddMinutes(3)).Error!.Code);

        // Finalizing while battle still running fails.
        Assert.Equal(
            "PlayerProfile.ActiveBattleInProgress",
            profile.CompletePendingDeactivation(hasActiveBattle: true, BaseUtc.AddMinutes(3)).Error!.Code);

        // Ongoing battle completes while DeactivationRequested -> rating updates.
        SessionId session2 = SessionId.New();
        DomainResult<PlayerRatingUpdatedEvent> pendingMatch = profile.ApplyRatedMatch(
            session2,
            seasonId,
            opponentId,
            PlayerMatchOutcome.Win,
            rawDelta: 30,
            antiWinTradingMultiplier: 0.5,
            totalTicks: 30,
            BaseUtc.AddMinutes(4));
        Assert.True(pendingMatch.IsSuccess);
        Assert.Equal(115, profile.CurrentRating.Value);

        // Complete pending deactivation once battle ends -> Deactivated & rating frozen.
        DomainResult<PlayerProfileDeactivatedEvent> finalized = profile.CompletePendingDeactivation(
            hasActiveBattle: false,
            BaseUtc.AddMinutes(5),
            Guid.NewGuid());
        Assert.True(finalized.IsSuccess);
        Assert.Equal(PlayerProfileStatus.Deactivated, profile.Status);
        Assert.True(profile.IsDeactivated);
        Assert.Equal(115, profile.FrozenRating!.Value.Value);
        Assert.Equal(BaseUtc.AddMinutes(5), profile.DeactivatedAtUtc);
        Assert.Equal(4, profile.DrainDomainEvents().Count);
        Assert.Empty(profile.DomainEvents);

        // Deactivated profile rejects further matches and deactivation calls; rating stays frozen.
        Assert.Equal(
            "PlayerProfile.AlreadyDeactivated",
            profile.ApplyRatedMatch(SessionId.New(), seasonId, opponentId, PlayerMatchOutcome.Win, 50, 1.0, 40, BaseUtc.AddMinutes(6)).Error!.Code);
        Assert.Equal(
            "PlayerProfile.AlreadyDeactivated",
            profile.RequestDeactivation(hasActiveBattle: false, BaseUtc.AddMinutes(6)).Error!.Code);
        Assert.Equal(
            "PlayerProfile.AlreadyDeactivated",
            profile.CompletePendingDeactivation(hasActiveBattle: false, BaseUtc.AddMinutes(6)).Error!.Code);
        Assert.Equal(115, profile.CurrentRating.Value);
        Assert.Equal(115, profile.FrozenRating!.Value.Value);

        // Direct Active -> Deactivated and DeactivationRequested -> Deactivated via RequestDeactivation(false).
        PlayerProfile directProfile = PlayerProfile.Create(PlayerId.New(), BaseUtc).Value;
        Assert.True(directProfile.RequestDeactivation(hasActiveBattle: false, BaseUtc.AddMinutes(1)).IsSuccess);
        Assert.Equal(PlayerProfileStatus.Deactivated, directProfile.Status);
        Assert.Equal(Rating.DefaultInitial, directProfile.FrozenRating);
        Assert.Equal(2, directProfile.DrainDomainEvents().Count);

        PlayerProfile retryProfile = PlayerProfile.Create(PlayerId.New(), BaseUtc).Value;
        Assert.True(retryProfile.RequestDeactivation(hasActiveBattle: true, BaseUtc.AddMinutes(1)).IsSuccess);
        Assert.True(retryProfile.RequestDeactivation(hasActiveBattle: false, BaseUtc.AddMinutes(2)).IsSuccess);
        Assert.Equal(PlayerProfileStatus.Deactivated, retryProfile.Status);
        Assert.Equal(Rating.DefaultInitial, retryProfile.FrozenRating);
    }

    [Fact]
    public void PlayerProfile_ValidationGuardsAndJsonRoundTripCoverAllBranches()
    {
        PlayerId playerId = PlayerId.New();
        PlayerId opponentId = PlayerId.New();
        SessionId sessionId = SessionId.New();
        SeasonId seasonId = SeasonId.Create("2026-S1");
        PlayerProfile profile = PlayerProfile.Create(playerId, BaseUtc).Value;

        Assert.Equal("PlayerProfile.EmptySessionId", profile.ApplyRatedMatch(default, seasonId, opponentId, PlayerMatchOutcome.Win, 10, 1.0, 10, BaseUtc).Error!.Code);
        Assert.Equal("PlayerProfile.EmptySeasonId", profile.ApplyRatedMatch(sessionId, default, opponentId, PlayerMatchOutcome.Win, 10, 1.0, 10, BaseUtc).Error!.Code);
        Assert.Equal("PlayerProfile.EmptyOpponentId", profile.ApplyRatedMatch(sessionId, seasonId, default, PlayerMatchOutcome.Win, 10, 1.0, 10, BaseUtc).Error!.Code);
        Assert.Equal("PlayerProfile.SelfOpponent", profile.ApplyRatedMatch(sessionId, seasonId, playerId, PlayerMatchOutcome.Win, 10, 1.0, 10, BaseUtc).Error!.Code);
        Assert.Equal("PlayerProfile.InvalidOutcome", profile.ApplyRatedMatch(sessionId, seasonId, opponentId, (PlayerMatchOutcome)99, 10, 1.0, 10, BaseUtc).Error!.Code);
        Assert.Equal("PlayerProfile.InvalidAntiWinTradingMultiplier", profile.ApplyRatedMatch(sessionId, seasonId, opponentId, PlayerMatchOutcome.Win, 10, double.NaN, 10, BaseUtc).Error!.Code);
        Assert.Equal("PlayerProfile.InvalidAntiWinTradingMultiplier", profile.ApplyRatedMatch(sessionId, seasonId, opponentId, PlayerMatchOutcome.Win, 10, -0.5, 10, BaseUtc).Error!.Code);
        Assert.Equal("PlayerProfile.InvalidAntiWinTradingMultiplier", profile.ApplyRatedMatch(sessionId, seasonId, opponentId, PlayerMatchOutcome.Win, 10, 1.5, 10, BaseUtc).Error!.Code);
        Assert.Equal("PlayerProfile.NegativeTotalTicks", profile.ApplyRatedMatch(sessionId, seasonId, opponentId, PlayerMatchOutcome.Win, 10, 1.0, -1, BaseUtc).Error!.Code);
        Assert.Equal("PlayerProfile.InvalidTimestamp", profile.ApplyRatedMatch(sessionId, seasonId, opponentId, PlayerMatchOutcome.Win, 10, 1.0, 10, default).Error!.Code);
        Assert.Equal("PlayerProfile.EmptyEventId", profile.ApplyRatedMatch(sessionId, seasonId, opponentId, PlayerMatchOutcome.Win, 10, 1.0, 10, BaseUtc, Guid.Empty).Error!.Code);

        Assert.Equal("PlayerProfile.InvalidTimestamp", profile.RequestDeactivation(false, default).Error!.Code);
        Assert.Equal("PlayerProfile.InvalidTimestamp", profile.RequestDeactivation(false, BaseUtc.AddMinutes(-1)).Error!.Code);
        Assert.Equal("PlayerProfile.EmptyEventId", profile.RequestDeactivation(false, BaseUtc, Guid.Empty).Error!.Code);
        Assert.Equal("PlayerProfile.EmptyEventId", profile.RequestDeactivation(false, BaseUtc, Guid.NewGuid(), Guid.Empty).Error!.Code);
        Guid sameEventId = Guid.NewGuid();
        Assert.Equal("PlayerProfile.DuplicateEventId", profile.RequestDeactivation(false, BaseUtc, sameEventId, sameEventId).Error!.Code);

        Assert.Equal("PlayerProfile.InvalidTimestamp", profile.CompletePendingDeactivation(false, default).Error!.Code);
        Assert.Equal("PlayerProfile.EmptyEventId", profile.CompletePendingDeactivation(false, BaseUtc, Guid.Empty).Error!.Code);

        Assert.True(profile.RequestDeactivation(hasActiveBattle: true, BaseUtc.AddMinutes(5)).IsSuccess);
        Assert.Equal("PlayerProfile.InvalidTimestamp", profile.RequestDeactivation(false, BaseUtc.AddMinutes(4)).Error!.Code);
        Assert.Equal("PlayerProfile.InvalidTimestamp", profile.CompletePendingDeactivation(false, BaseUtc.AddMinutes(4)).Error!.Code);

        // JSON round-trip for Active, DeactivationRequested, and Deactivated profiles.
        PlayerProfile activeProfile = PlayerProfile.Create(PlayerId.New(), BaseUtc).Value;
        Assert.True(activeProfile.ApplyRatedMatch(SessionId.New(), seasonId, opponentId, PlayerMatchOutcome.Draw, 0, 1.0, 15, BaseUtc.AddMinutes(1)).IsSuccess);
        PlayerProfile activeRoundTripped = JsonSerializer.Deserialize<PlayerProfile>(
            JsonSerializer.Serialize(activeProfile, IgnoreDefaultJsonOptions),
            IgnoreDefaultJsonOptions)!;
        Assert.Equal(activeProfile.PlayerId, activeRoundTripped.PlayerId);
        Assert.Equal(PlayerProfileStatus.Active, activeRoundTripped.Status);
        Assert.Single(activeRoundTripped.MatchHistory);

        PlayerProfile pendingRoundTripped = JsonSerializer.Deserialize<PlayerProfile>(
            JsonSerializer.Serialize(profile, IgnoreDefaultJsonOptions),
            IgnoreDefaultJsonOptions)!;
        Assert.Equal(PlayerProfileStatus.DeactivationRequested, pendingRoundTripped.Status);
        Assert.Equal(profile.DeactivationRequestedAtUtc, pendingRoundTripped.DeactivationRequestedAtUtc);

        Assert.True(profile.CompletePendingDeactivation(hasActiveBattle: false, BaseUtc.AddMinutes(10)).IsSuccess);
        PlayerProfile deactivatedRoundTripped = JsonSerializer.Deserialize<PlayerProfile>(
            JsonSerializer.Serialize(profile, IgnoreDefaultJsonOptions),
            IgnoreDefaultJsonOptions)!;
        Assert.Equal(PlayerProfileStatus.Deactivated, deactivatedRoundTripped.Status);
        Assert.Equal(profile.FrozenRating, deactivatedRoundTripped.FrozenRating);
        Assert.Equal(profile.DeactivatedAtUtc, deactivatedRoundTripped.DeactivatedAtUtc);

        // Invalid JSON payload throws JsonException.
        string badProfileJson = $$"""
            {
              "PlayerId": "{{playerId}}",
              "CurrentRating": 1000,
              "FrozenRating": 1000,
              "Status": 1,
              "CreatedAtUtc": "2026-12-17T10:00:00Z",
              "MatchHistory": []
            }
            """;
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<PlayerProfile>(badProfileJson, DefaultJsonOptions));

        // Direct Restore validation coverage for all states and edge cases.
        Rating rating = Rating.DefaultInitial;
        PlayerRatedMatchEntry validEntry = new(sessionId, seasonId, opponentId, PlayerMatchOutcome.Win, rating, Rating.Create(1016).Value, 16, 1.0, 20, BaseUtc.AddMinutes(1));
        PlayerRatedMatchEntry selfEntry = new(SessionId.New(), seasonId, playerId, PlayerMatchOutcome.Win, rating, Rating.Create(1016).Value, 16, 1.0, 20, BaseUtc.AddMinutes(1));

        Assert.Equal("PlayerProfile.EmptyPlayerId", PlayerProfile.Restore(default, rating, null, PlayerProfileStatus.Active, BaseUtc, null, null, []).Error!.Code);
        Assert.Equal("PlayerProfile.InvalidCurrentRating", PlayerProfile.Restore(playerId, default, null, PlayerProfileStatus.Active, BaseUtc, null, null, []).Error!.Code);
        Assert.Equal("PlayerProfile.InvalidTimestamp", PlayerProfile.Restore(playerId, rating, null, PlayerProfileStatus.Active, default, null, null, []).Error!.Code);
        Assert.Equal("PlayerProfile.InvalidStatus", PlayerProfile.Restore(playerId, rating, null, (PlayerProfileStatus)99, BaseUtc, null, null, []).Error!.Code);

        // Active state restore invariants.
        Assert.Equal("PlayerProfile.InvalidFrozenRating", PlayerProfile.Restore(playerId, rating, rating, PlayerProfileStatus.Active, BaseUtc, null, null, []).Error!.Code);
        Assert.Equal("PlayerProfile.InvalidDeactivationTimestamp", PlayerProfile.Restore(playerId, rating, null, PlayerProfileStatus.Active, BaseUtc, BaseUtc, null, []).Error!.Code);
        Assert.Equal("PlayerProfile.InvalidDeactivatedTimestamp", PlayerProfile.Restore(playerId, rating, null, PlayerProfileStatus.Active, BaseUtc, null, BaseUtc, []).Error!.Code);

        // DeactivationRequested state restore invariants.
        Assert.Equal("PlayerProfile.InvalidFrozenRating", PlayerProfile.Restore(playerId, rating, rating, PlayerProfileStatus.DeactivationRequested, BaseUtc, BaseUtc, null, []).Error!.Code);
        Assert.Equal("PlayerProfile.MissingDeactivationTimestamp", PlayerProfile.Restore(playerId, rating, null, PlayerProfileStatus.DeactivationRequested, BaseUtc, null, null, []).Error!.Code);
        Assert.Equal("PlayerProfile.MissingDeactivationTimestamp", PlayerProfile.Restore(playerId, rating, null, PlayerProfileStatus.DeactivationRequested, BaseUtc, default(DateTimeOffset), null, []).Error!.Code);
        Assert.Equal("PlayerProfile.InvalidDeactivationTimestamp", PlayerProfile.Restore(playerId, rating, null, PlayerProfileStatus.DeactivationRequested, BaseUtc, BaseUtc.AddMinutes(-1), null, []).Error!.Code);
        Assert.Equal("PlayerProfile.InvalidDeactivatedTimestamp", PlayerProfile.Restore(playerId, rating, null, PlayerProfileStatus.DeactivationRequested, BaseUtc, BaseUtc, BaseUtc, []).Error!.Code);

        // Deactivated state restore invariants.
        Assert.Equal("PlayerProfile.InvalidFrozenRating", PlayerProfile.Restore(playerId, rating, null, PlayerProfileStatus.Deactivated, BaseUtc, BaseUtc, BaseUtc, []).Error!.Code);
        Assert.Equal("PlayerProfile.InvalidFrozenRating", PlayerProfile.Restore(playerId, rating, default(Rating), PlayerProfileStatus.Deactivated, BaseUtc, BaseUtc, BaseUtc, []).Error!.Code);
        Assert.Equal("PlayerProfile.InvalidFrozenRating", PlayerProfile.Restore(playerId, rating, Rating.Create(1100).Value, PlayerProfileStatus.Deactivated, BaseUtc, BaseUtc, BaseUtc, []).Error!.Code);
        Assert.Equal("PlayerProfile.MissingDeactivationTimestamp", PlayerProfile.Restore(playerId, rating, rating, PlayerProfileStatus.Deactivated, BaseUtc, null, BaseUtc, []).Error!.Code);
        Assert.Equal("PlayerProfile.MissingDeactivationTimestamp", PlayerProfile.Restore(playerId, rating, rating, PlayerProfileStatus.Deactivated, BaseUtc, default(DateTimeOffset), BaseUtc, []).Error!.Code);
        Assert.Equal("PlayerProfile.InvalidDeactivationTimestamp", PlayerProfile.Restore(playerId, rating, rating, PlayerProfileStatus.Deactivated, BaseUtc, BaseUtc.AddMinutes(-1), BaseUtc, []).Error!.Code);
        Assert.Equal("PlayerProfile.MissingDeactivatedTimestamp", PlayerProfile.Restore(playerId, rating, rating, PlayerProfileStatus.Deactivated, BaseUtc, BaseUtc, null, []).Error!.Code);
        Assert.Equal("PlayerProfile.MissingDeactivatedTimestamp", PlayerProfile.Restore(playerId, rating, rating, PlayerProfileStatus.Deactivated, BaseUtc, BaseUtc, default(DateTimeOffset), []).Error!.Code);
        Assert.Equal("PlayerProfile.InvalidDeactivatedTimestamp", PlayerProfile.Restore(playerId, rating, rating, PlayerProfileStatus.Deactivated, BaseUtc, BaseUtc.AddMinutes(2), BaseUtc.AddMinutes(1), []).Error!.Code);

        // Match history restore invariants.
        Assert.Equal("PlayerProfile.MissingMatchHistory", PlayerProfile.Restore(playerId, rating, null, PlayerProfileStatus.Active, BaseUtc, null, null, null).Error!.Code);
        Assert.Equal("PlayerProfile.NullMatchEntry", PlayerProfile.Restore(playerId, rating, null, PlayerProfileStatus.Active, BaseUtc, null, null, [null!]).Error!.Code);
        Assert.Equal("PlayerProfile.SelfOpponent", PlayerProfile.Restore(playerId, rating, null, PlayerProfileStatus.Active, BaseUtc, null, null, [selfEntry]).Error!.Code);
        Assert.Equal("PlayerProfile.DuplicateSession", PlayerProfile.Restore(playerId, rating, null, PlayerProfileStatus.Active, BaseUtc, null, null, [validEntry, validEntry]).Error!.Code);
    }

    [Fact]
    public void PlayerRatedMatchHistory_ProjectsOrdersValidatesAndRoundTripsJson()
    {
        PlayerId playerId = PlayerId.New();
        PlayerId opponentId = PlayerId.New();
        SeasonId seasonId = SeasonId.Create("2026-S1");
        PlayerProfile profile = PlayerProfile.Create(playerId, BaseUtc).Value;

        Assert.Throws<ArgumentNullException>(() => PlayerRatedMatchHistory.FromProfile(null!));

        SessionId s1 = SessionId.New();
        SessionId s2 = SessionId.New();
        SessionId s3 = SessionId.New();
        Assert.True(profile.ApplyRatedMatch(s1, seasonId, opponentId, PlayerMatchOutcome.Win, 16, 1.0, 25, BaseUtc.AddMinutes(3)).IsSuccess);
        Assert.True(profile.ApplyRatedMatch(s2, seasonId, opponentId, PlayerMatchOutcome.Loss, -16, 1.0, 25, BaseUtc.AddMinutes(1)).IsSuccess);
        Assert.True(profile.ApplyRatedMatch(s3, seasonId, opponentId, PlayerMatchOutcome.Draw, 0, 1.0, 25, BaseUtc.AddMinutes(2)).IsSuccess);
        Assert.True(profile.RequestDeactivation(hasActiveBattle: false, BaseUtc.AddMinutes(5)).IsSuccess);

        PlayerRatedMatchHistory history = profile.CreateMatchHistoryReadModel();
        Assert.Equal(playerId, history.PlayerId);
        Assert.Equal(PlayerProfileStatus.Deactivated, history.Status);
        Assert.Equal(profile.CurrentRating, history.FrozenRating);
        Assert.Equal(3, history.TotalMatches);
        Assert.Equal(1, history.Wins);
        Assert.Equal(1, history.Losses);
        Assert.Equal(1, history.Draws);
        Assert.Equal([s2, s3, s1], history.Entries.Select(static e => e.SessionId).ToArray());

        string json = JsonSerializer.Serialize(history, IgnoreDefaultJsonOptions);
        PlayerRatedMatchHistory restored = JsonSerializer.Deserialize<PlayerRatedMatchHistory>(json, IgnoreDefaultJsonOptions)!;
        Assert.Equal(history.PlayerId, restored.PlayerId);
        Assert.Equal(history.CurrentRating, restored.CurrentRating);
        Assert.Equal(history.Status, restored.Status);
        Assert.Equal(history.FrozenRating, restored.FrozenRating);
        Assert.Equal(history.Entries, restored.Entries);

        string badHistoryJson = $$"""
            {
              "PlayerId": "{{playerId}}",
              "CurrentRating": 1000,
              "Status": 3,
              "FrozenRating": null,
              "Entries": []
            }
            """;
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<PlayerRatedMatchHistory>(badHistoryJson, DefaultJsonOptions));

        Rating rating = Rating.DefaultInitial;
        PlayerRatedMatchEntry validEntry = new(s1, seasonId, opponentId, PlayerMatchOutcome.Win, rating, Rating.Create(1016).Value, 16, 1.0, 20, BaseUtc);
        PlayerRatedMatchEntry selfEntry = new(s2, seasonId, playerId, PlayerMatchOutcome.Win, rating, Rating.Create(1016).Value, 16, 1.0, 20, BaseUtc);

        Assert.Equal("PlayerRatedMatchHistory.EmptyPlayerId", PlayerRatedMatchHistory.Restore(default, rating, PlayerProfileStatus.Active, null, []).Error!.Code);
        Assert.Equal("PlayerRatedMatchHistory.InvalidCurrentRating", PlayerRatedMatchHistory.Restore(playerId, default, PlayerProfileStatus.Active, null, []).Error!.Code);
        Assert.Equal("PlayerRatedMatchHistory.InvalidStatus", PlayerRatedMatchHistory.Restore(playerId, rating, (PlayerProfileStatus)99, null, []).Error!.Code);
        Assert.Equal("PlayerRatedMatchHistory.InvalidFrozenRating", PlayerRatedMatchHistory.Restore(playerId, rating, PlayerProfileStatus.Deactivated, null, []).Error!.Code);
        Assert.Equal("PlayerRatedMatchHistory.InvalidFrozenRating", PlayerRatedMatchHistory.Restore(playerId, rating, PlayerProfileStatus.Deactivated, default(Rating), []).Error!.Code);
        Assert.Equal("PlayerRatedMatchHistory.InvalidFrozenRating", PlayerRatedMatchHistory.Restore(playerId, rating, PlayerProfileStatus.Deactivated, Rating.Create(1200).Value, []).Error!.Code);
        Assert.Equal("PlayerRatedMatchHistory.UnexpectedFrozenRating", PlayerRatedMatchHistory.Restore(playerId, rating, PlayerProfileStatus.Active, rating, []).Error!.Code);
        Assert.Equal("PlayerRatedMatchHistory.MissingEntries", PlayerRatedMatchHistory.Restore(playerId, rating, PlayerProfileStatus.Active, null, null).Error!.Code);
        Assert.Equal("PlayerRatedMatchHistory.NullEntry", PlayerRatedMatchHistory.Restore(playerId, rating, PlayerProfileStatus.Active, null, [null!]).Error!.Code);
        Assert.Equal("PlayerRatedMatchHistory.SelfOpponent", PlayerRatedMatchHistory.Restore(playerId, rating, PlayerProfileStatus.Active, null, [selfEntry]).Error!.Code);
        Assert.Equal("PlayerRatedMatchHistory.DuplicateSession", PlayerRatedMatchHistory.Restore(playerId, rating, PlayerProfileStatus.Active, null, [validEntry, validEntry]).Error!.Code);
        Assert.True(PlayerRatedMatchHistory.Restore(playerId, rating, PlayerProfileStatus.Active, null, [validEntry]).IsSuccess);
    }
}
