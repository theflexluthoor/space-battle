using System.Text.Json;
using System.Text.Json.Serialization;

using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;
using SpaceBattle.Tournament.Profiles;
using SpaceBattle.Tournament.RatingSystem;

namespace SpaceBattle.Tournament.Tests;

public sealed class RatingAndAntiWinTradingTests
{
    private static readonly DateTimeOffset BaseUtc = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);

    private static readonly JsonSerializerOptions IgnoreDefaultJsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
    };

    [Fact]
    public void EloRatingConfigAndModels_ValidateInvariantsAndRoundTripJson()
    {
        Assert.True(EloRatingConfig.Default.IsInitialized);
        Assert.Equal(32, EloRatingConfig.Default.KFactor);
        Assert.Equal(400.0, EloRatingConfig.Default.ScaleFactor);

        Assert.Equal("EloRatingConfig.InvalidKFactor", EloRatingConfig.Create(0, 400.0).Error!.Code);
        Assert.Equal("EloRatingConfig.InvalidScaleFactor", EloRatingConfig.Create(32, 0.0).Error!.Code);
        Assert.Equal("EloRatingConfig.InvalidScaleFactor", EloRatingConfig.Create(32, double.NaN).Error!.Code);

        EloRatingConfig custom = EloRatingConfig.Create(24, 300.0).Value;
        EloRatingConfig restoredConfig = JsonSerializer.Deserialize<EloRatingConfig>(
            JsonSerializer.Serialize(custom, IgnoreDefaultJsonOptions),
            IgnoreDefaultJsonOptions);
        Assert.Equal(custom, restoredConfig);

        Assert.Throws<JsonException>(() => JsonSerializer.Serialize(default(EloRatingConfig), IgnoreDefaultJsonOptions));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<EloRatingConfig>("{\"KFactor\":0,\"ScaleFactor\":400}", IgnoreDefaultJsonOptions));

        PlayerId p1 = PlayerId.New();
        PlayerId p2 = PlayerId.New();
        PlayerId p3 = PlayerId.New();
        Rating r1 = Rating.Create(1200).Value;
        Rating r2 = Rating.Create(1000).Value;

        RatingCalculationRequest victoryRequest = RatingCalculationRequest.CreateVictory(p1, r1, p2, r2, p1);
        RatingCalculationRequest restoredVictory = JsonSerializer.Deserialize<RatingCalculationRequest>(
            JsonSerializer.Serialize(victoryRequest, IgnoreDefaultJsonOptions),
            IgnoreDefaultJsonOptions)!;
        Assert.Equal(victoryRequest, restoredVictory);

        RatingCalculationRequest drawRequest = RatingCalculationRequest.CreateDraw(p1, r1, p2, r2);
        RatingCalculationRequest restoredDraw = JsonSerializer.Deserialize<RatingCalculationRequest>(
            JsonSerializer.Serialize(drawRequest, IgnoreDefaultJsonOptions),
            IgnoreDefaultJsonOptions)!;
        Assert.Equal(drawRequest, restoredDraw);

        Assert.Throws<ArgumentNullException>(() => RatingCalculationRequest.FromEvent(null!, r1, r2));
        Assert.Throws<ArgumentException>(() => RatingCalculationRequest.CreateVictory(default, r1, p2, r2, p1));
        Assert.Throws<ArgumentException>(() => RatingCalculationRequest.CreateVictory(p1, default, p2, r2, p1));
        Assert.Throws<ArgumentException>(() => RatingCalculationRequest.CreateVictory(p1, r1, default, r2, p1));
        Assert.Throws<ArgumentException>(() => RatingCalculationRequest.CreateVictory(p1, r1, p2, default, p1));
        Assert.Throws<ArgumentException>(() => RatingCalculationRequest.CreateVictory(p1, r1, p1, r2, p1));
        Assert.Throws<ArgumentException>(() => RatingCalculationRequest.CreateVictory(p1, r1, p2, r2, default));
        Assert.Throws<ArgumentException>(() => RatingCalculationRequest.CreateVictory(p1, r1, p2, r2, p3));

        string missingWinnerJson = $$"""
            {
              "FirstPlayerId": "{{p1}}",
              "FirstPlayerRating": 1200,
              "SecondPlayerId": "{{p2}}",
              "SecondPlayerRating": 1000,
              "Outcome": 1,
              "WinnerId": null
            }
            """;
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<RatingCalculationRequest>(missingWinnerJson, IgnoreDefaultJsonOptions));

        string drawWithWinnerJson = $$"""
            {
              "FirstPlayerId": "{{p1}}",
              "FirstPlayerRating": 1200,
              "SecondPlayerId": "{{p2}}",
              "SecondPlayerRating": 1000,
              "Outcome": 2,
              "WinnerId": "{{p1}}"
            }
            """;
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<RatingCalculationRequest>(drawWithWinnerJson, IgnoreDefaultJsonOptions));

        string invalidOutcomeJson = $$"""
            {
              "FirstPlayerId": "{{p1}}",
              "FirstPlayerRating": 1200,
              "SecondPlayerId": "{{p2}}",
              "SecondPlayerRating": 1000,
              "Outcome": 99,
              "WinnerId": null
            }
            """;
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<RatingCalculationRequest>(invalidOutcomeJson, IgnoreDefaultJsonOptions));

        RatingCalculationResult zeroResult = new(0, 0, 0.5, 0.5);
        RatingCalculationResult restoredResult = JsonSerializer.Deserialize<RatingCalculationResult>(
            JsonSerializer.Serialize(zeroResult, IgnoreDefaultJsonOptions),
            IgnoreDefaultJsonOptions)!;
        Assert.Equal(zeroResult, restoredResult);

        Assert.Throws<ArgumentOutOfRangeException>(() => new RatingCalculationResult(0, 0, double.NaN, 0.5));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RatingCalculationResult(0, 0, -0.1, 0.5));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RatingCalculationResult(0, 0, 1.1, 0.5));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RatingCalculationResult(0, 0, 0.5, double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RatingCalculationResult(0, 0, 0.5, -0.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RatingCalculationResult(0, 0, 0.5, 1.1));
    }

    [Fact]
    public void EloRatingCalculator_ComputesVictoryDefeatDrawAndExtremeGapsAccurately()
    {
        Assert.Throws<ArgumentException>(() => new EloRatingCalculator(default(EloRatingConfig)));
        EloRatingCalculator calculator = new();
        Assert.Equal(EloRatingConfig.Default, calculator.Config);
        Assert.Throws<ArgumentNullException>(() => calculator.Calculate(null!));

        PlayerId p1 = PlayerId.New();
        PlayerId p2 = PlayerId.New();
        Rating r1000 = Rating.DefaultInitial;

        RatingCalculationResult equalFirstWins = calculator.Calculate(
            RatingCalculationRequest.CreateVictory(p1, r1000, p2, r1000, p1));
        Assert.Equal(16, equalFirstWins.FirstPlayerDelta);
        Assert.Equal(-16, equalFirstWins.SecondPlayerDelta);
        Assert.Equal(0.5, equalFirstWins.FirstPlayerExpectedScore, 6);
        Assert.Equal(0.5, equalFirstWins.SecondPlayerExpectedScore, 6);

        RatingCalculationResult equalSecondWins = calculator.Calculate(
            RatingCalculationRequest.CreateVictory(p1, r1000, p2, r1000, p2));
        Assert.Equal(-16, equalSecondWins.FirstPlayerDelta);
        Assert.Equal(16, equalSecondWins.SecondPlayerDelta);

        RatingCalculationResult equalDraw = calculator.Calculate(
            RatingCalculationRequest.CreateDraw(p1, r1000, p2, r1000));
        Assert.Equal(0, equalDraw.FirstPlayerDelta);
        Assert.Equal(0, equalDraw.SecondPlayerDelta);

        RatingCalculationResult upsetDraw = calculator.Calculate(
            RatingCalculationRequest.CreateDraw(p1, Rating.Create(1400).Value, p2, Rating.Create(1000).Value));
        Assert.True(upsetDraw.FirstPlayerDelta < 0);
        Assert.True(upsetDraw.SecondPlayerDelta > 0);
        Assert.Equal(-upsetDraw.FirstPlayerDelta, upsetDraw.SecondPlayerDelta);

        // Extreme gap must remain finite without NaN/Infinity.
        RatingCalculationResult extremeGap = calculator.Calculate(
            RatingCalculationRequest.CreateVictory(p1, Rating.Create(100).Value, p2, Rating.Create(int.MaxValue).Value, p1));
        Assert.Equal(32, extremeGap.FirstPlayerDelta);
        Assert.Equal(-32, extremeGap.SecondPlayerDelta);
        Assert.Equal(0.0, extremeGap.FirstPlayerExpectedScore);
        Assert.Equal(1.0, extremeGap.SecondPlayerExpectedScore);

        // FromEvent convenience factory for Victory and Draw.
        BattleSessionCompletedEvent victoryEvent = BattleSessionCompletedEvent.CreateVictory(
            SessionId.New(),
            SeasonId.Create("2026-S1"),
            p1,
            p2,
            p2,
            isRated: true,
            totalTicks: 20,
            BaseUtc);
        RatingCalculationRequest fromVictory = RatingCalculationRequest.FromEvent(victoryEvent, r1000, r1000);
        Assert.Equal(BattleOutcome.Victory, fromVictory.Outcome);
        Assert.Equal(p2, fromVictory.WinnerId);

        BattleSessionCompletedEvent drawEvent = BattleSessionCompletedEvent.CreateDraw(
            SessionId.New(),
            SeasonId.Create("2026-S1"),
            p1,
            p2,
            isRated: true,
            totalTicks: 20,
            BaseUtc);
        RatingCalculationRequest fromDraw = RatingCalculationRequest.FromEvent(drawEvent, r1000, r1000);
        Assert.Equal(BattleOutcome.Draw, fromDraw.Outcome);
        Assert.Null(fromDraw.WinnerId);
    }

    [Fact]
    public void SlidingWindowAntiWinTradingPolicy_EnforcesPairDecayWindowExpiryAndShortMatchPenalty()
    {
        Assert.True(AntiWinTradingConfig.Default.IsInitialized);
        Assert.Equal("AntiWinTradingConfig.InvalidWindowDuration", AntiWinTradingConfig.Create(TimeSpan.Zero, 3, 6, 0.5, 10, 0.0).Error!.Code);
        Assert.Equal("AntiWinTradingConfig.InvalidMaxFullRewardMatches", AntiWinTradingConfig.Create(TimeSpan.FromMinutes(30), 0, 6, 0.5, 10, 0.0).Error!.Code);
        Assert.Equal("AntiWinTradingConfig.InvalidMaxRewardedMatches", AntiWinTradingConfig.Create(TimeSpan.FromMinutes(30), 4, 3, 0.5, 10, 0.0).Error!.Code);
        Assert.Equal("AntiWinTradingConfig.InvalidDecayFactor", AntiWinTradingConfig.Create(TimeSpan.FromMinutes(30), 3, 6, 0.0, 10, 0.0).Error!.Code);
        Assert.Equal("AntiWinTradingConfig.InvalidDecayFactor", AntiWinTradingConfig.Create(TimeSpan.FromMinutes(30), 3, 6, 1.0, 10, 0.0).Error!.Code);
        Assert.Equal("AntiWinTradingConfig.InvalidDecayFactor", AntiWinTradingConfig.Create(TimeSpan.FromMinutes(30), 3, 6, double.NaN, 10, 0.0).Error!.Code);
        Assert.Equal("AntiWinTradingConfig.InvalidMinimumCredibleTicks", AntiWinTradingConfig.Create(TimeSpan.FromMinutes(30), 3, 6, 0.5, 0, 0.0).Error!.Code);
        Assert.Equal("AntiWinTradingConfig.InvalidShortMatchMultiplier", AntiWinTradingConfig.Create(TimeSpan.FromMinutes(30), 3, 6, 0.5, 10, -0.1).Error!.Code);
        Assert.Equal("AntiWinTradingConfig.InvalidShortMatchMultiplier", AntiWinTradingConfig.Create(TimeSpan.FromMinutes(30), 3, 6, 0.5, 10, 1.0).Error!.Code);
        Assert.Equal("AntiWinTradingConfig.InvalidShortMatchMultiplier", AntiWinTradingConfig.Create(TimeSpan.FromMinutes(30), 3, 6, 0.5, 10, double.NaN).Error!.Code);

        AntiWinTradingConfig customConfig = AntiWinTradingConfig.Create(TimeSpan.FromMinutes(30), 2, 4, 0.5, 10, 0.25).Value;
        AntiWinTradingConfig restoredConfig = JsonSerializer.Deserialize<AntiWinTradingConfig>(
            JsonSerializer.Serialize(customConfig, IgnoreDefaultJsonOptions),
            IgnoreDefaultJsonOptions);
        Assert.Equal(customConfig, restoredConfig);

        Assert.Throws<JsonException>(() => JsonSerializer.Serialize(default(AntiWinTradingConfig), IgnoreDefaultJsonOptions));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<AntiWinTradingConfig>(
            "{\"WindowDuration\":\"00:00:00\",\"MaxFullRewardMatchesInWindow\":2,\"MaxRewardedMatchesInWindow\":4,\"DecayFactorPerExcessMatch\":0.5,\"MinimumCredibleTicks\":10,\"ShortMatchMultiplier\":0.25}",
            IgnoreDefaultJsonOptions));

        Assert.Throws<ArgumentException>(() => new SlidingWindowAntiWinTradingPolicy(default(AntiWinTradingConfig)));
        SlidingWindowAntiWinTradingPolicy policy = new(customConfig);
        Assert.Equal(customConfig, policy.Config);
        Assert.Throws<ArgumentNullException>(() => policy.Evaluate(null!));

        PlayerId p1 = PlayerId.New();
        PlayerId p2 = PlayerId.New();
        PlayerId p3 = PlayerId.New();
        SeasonId seasonId = SeasonId.Create("2026-S1");
        Rating r1000 = Rating.DefaultInitial;

        Assert.Throws<ArgumentException>(() => new AntiWinTradingContext(default, p2, 10, BaseUtc, []));
        Assert.Throws<ArgumentException>(() => new AntiWinTradingContext(p1, default, 10, BaseUtc, []));
        Assert.Throws<ArgumentException>(() => new AntiWinTradingContext(p1, p1, 10, BaseUtc, []));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AntiWinTradingContext(p1, p2, -1, BaseUtc, []));
        Assert.Throws<ArgumentException>(() => new AntiWinTradingContext(p1, p2, 10, default, []));
        Assert.Throws<ArgumentNullException>(() => new AntiWinTradingContext(p1, p2, 10, BaseUtc, null!));
        Assert.Throws<ArgumentException>(() => new AntiWinTradingContext(p1, p2, 10, BaseUtc, [null!]));

        Assert.Throws<ArgumentOutOfRangeException>(() => new AntiWinTradingEvaluation(double.NaN, 0, false, false));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AntiWinTradingEvaluation(-0.1, 0, false, false));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AntiWinTradingEvaluation(1.1, 0, false, false));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AntiWinTradingEvaluation(1.0, -1, false, false));

        // History includes: 1 match against p3 (ignored), 1 old match against p2 outside window (ignored),
        // 2 matches against p2 inside window (including 1 slightly in the future for out-of-order clock robustness).
        List<PlayerRatedMatchEntry> history =
        [
            new PlayerRatedMatchEntry(SessionId.New(), seasonId, p3, PlayerMatchOutcome.Win, r1000, r1000, 16, 1.0, 25, BaseUtc.AddMinutes(-5)),
            new PlayerRatedMatchEntry(SessionId.New(), seasonId, p2, PlayerMatchOutcome.Win, r1000, r1000, 16, 1.0, 25, BaseUtc.AddMinutes(-45)),
            new PlayerRatedMatchEntry(SessionId.New(), seasonId, p2, PlayerMatchOutcome.Win, r1000, r1000, 16, 1.0, 25, BaseUtc.AddMinutes(-10)),
            new PlayerRatedMatchEntry(SessionId.New(), seasonId, p2, PlayerMatchOutcome.Win, r1000, r1000, 16, 1.0, 25, BaseUtc.AddMinutes(2)),
        ];

        // 0 recent matches with empty history -> full reward 1.0.
        AntiWinTradingContext freshContext = new(p1, p2, 25, BaseUtc, []);
        Assert.Equal(p1, freshContext.FirstPlayerId);
        AntiWinTradingEvaluation freshEval = policy.Evaluate(freshContext);
        Assert.Equal(1.0, freshEval.GainMultiplier);
        Assert.False(freshEval.IsDamped);
        Assert.False(freshEval.IsPairFrequencyPenaltyApplied);
        Assert.False(freshEval.IsShortMatchPenaltyApplied);

        // 2 recent matches (equals MaxFullRewardMatchesInWindow=2) -> excess=1 -> 0.5.
        AntiWinTradingEvaluation decayedEval = policy.Evaluate(new AntiWinTradingContext(p1, p2, 25, BaseUtc, history));
        Assert.Equal(2, decayedEval.RecentPairMatchCount);
        Assert.Equal(0.5, decayedEval.GainMultiplier, 6);
        Assert.True(decayedEval.IsDamped);
        Assert.True(decayedEval.IsPairFrequencyPenaltyApplied);
        Assert.False(decayedEval.IsShortMatchPenaltyApplied);

        // Combine pair decay (0.5) with short match penalty (0.25) -> 0.125.
        AntiWinTradingEvaluation combinedEval = policy.Evaluate(new AntiWinTradingContext(p1, p2, 5, BaseUtc, history));
        Assert.Equal(0.125, combinedEval.GainMultiplier, 6);
        Assert.True(combinedEval.IsPairFrequencyPenaltyApplied);
        Assert.True(combinedEval.IsShortMatchPenaltyApplied);

        // 4+ recent matches (>= MaxRewardedMatchesInWindow=4) -> 0.0.
        history.Add(new PlayerRatedMatchEntry(SessionId.New(), seasonId, p2, PlayerMatchOutcome.Win, r1000, r1000, 16, 0.5, 25, BaseUtc.AddMinutes(-3)));
        history.Add(new PlayerRatedMatchEntry(SessionId.New(), seasonId, p2, PlayerMatchOutcome.Win, r1000, r1000, 16, 0.25, 25, BaseUtc.AddMinutes(-1)));
        AntiWinTradingEvaluation blockedEval = policy.Evaluate(new AntiWinTradingContext(p1, p2, 25, BaseUtc, history));
        Assert.Equal(4, blockedEval.RecentPairMatchCount);
        Assert.Equal(0.0, blockedEval.GainMultiplier);
        Assert.True(blockedEval.IsPairFrequencyPenaltyApplied);

        // JSON round-trip of evaluation with default values (0.0, 0, false).
        AntiWinTradingEvaluation restoredEval = JsonSerializer.Deserialize<AntiWinTradingEvaluation>(
            JsonSerializer.Serialize(blockedEval, IgnoreDefaultJsonOptions),
            IgnoreDefaultJsonOptions)!;
        Assert.Equal(blockedEval, restoredEval);

        // Default policy constructor works with AntiWinTradingConfig.Default.
        SlidingWindowAntiWinTradingPolicy defaultPolicy = new();
        AntiWinTradingEvaluation shortThrow = defaultPolicy.Evaluate(new AntiWinTradingContext(p1, p2, 0, BaseUtc, []));
        Assert.Equal(0.0, shortThrow.GainMultiplier);
        Assert.True(shortThrow.IsShortMatchPenaltyApplied);
    }
}
