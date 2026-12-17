using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Serialization;

using SpaceBattle.BattleCore.Catalogs;
using SpaceBattle.BattleCore.Damage;
using SpaceBattle.BattleCore.Entities;
using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Tests;

public sealed class DamageModelTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 5, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void DamageModelConfig_Create_ShouldValidateMultipliersAndPenetrationRatio()
    {
        DamageModelConfig defaultConfig = default;
        Assert.False(defaultConfig.IsInitialized);
        Assert.True(DamageModelConfig.Standard.IsInitialized);

        Assert.True(DamageModelConfig.Create(0.0, 1.0).IsFailure);
        Assert.True(DamageModelConfig.Create(-1.0, 1.0).IsFailure);
        Assert.True(DamageModelConfig.Create(double.NaN, 1.0).IsFailure);

        Assert.True(DamageModelConfig.Create(1.0, 0.0).IsFailure);
        Assert.True(DamageModelConfig.Create(1.0, -1.0).IsFailure);
        Assert.True(DamageModelConfig.Create(1.0, double.PositiveInfinity).IsFailure);

        Assert.True(DamageModelConfig.Create(1.0, 1.0, -0.1).IsFailure);
        Assert.True(DamageModelConfig.Create(1.0, 1.0, 1.1).IsFailure);
        Assert.True(DamageModelConfig.Create(1.0, 1.0, double.NaN).IsFailure);

        DomainResult<DamageModelConfig> valid = DamageModelConfig.Create(1.5, 2.0, 0.25);
        Assert.True(valid.IsSuccess);
        Assert.True(valid.Value.IsInitialized);
        Assert.Equal(1.5, valid.Value.ShieldMultiplier);
        Assert.Equal(2.0, valid.Value.HullMultiplier);
        Assert.Equal(0.25, valid.Value.ShieldPenetrationRatio);
    }

    [Fact]
    public void ShieldFirstDamageModel_CreateAndConfigure_ShouldEmitConfiguredEventAndRejectDefaultConfig()
    {
        FixedTimeProvider clock = new(BaseTime);

        Assert.True(ShieldFirstDamageModel.Create(default, clock).IsFailure);

        DamageModelConfig custom = DamageModelConfig.Create(1.5, 1.25, 0.2).Value;
        DomainResult<ShieldFirstDamageModel> created = ShieldFirstDamageModel.Create(custom, clock);
        Assert.True(created.IsSuccess);

        ShieldFirstDamageModel model = created.Value;
        Assert.Equal(custom, model.Configuration);
        DamageModelConfiguredEvent evt = Assert.IsType<DamageModelConfiguredEvent>(Assert.Single(model.DomainEvents));
        Assert.NotEqual(Guid.Empty, evt.EventId);
        Assert.Equal(BaseTime, evt.OccurredAtUtc);
        Assert.Equal(custom, evt.Configuration);

        model.ClearDomainEvents();
        Assert.Empty(model.DomainEvents);

        Assert.True(model.Configure(default).IsFailure);
        Assert.Empty(model.DomainEvents);

        Assert.True(model.Configure(DamageModelConfig.Standard).IsSuccess);
        Assert.Equal(DamageModelConfig.Standard, model.Configuration);
        Assert.Single(model.DomainEvents);
    }

    [Fact]
    public void ShieldFirstDamageModel_StandardPolicy_ShouldAbsorbWithShieldAndOverflowToHull()
    {
        ShieldFirstDamageModel model = new(new FixedTimeProvider(BaseTime));

        Assert.True(model.CalculateDamage(-5, HitPoints.Full(50).Value).IsFailure);

        DamageBreakdown zero = model.CalculateDamage(0, HitPoints.Full(50).Value).Value;
        Assert.Equal(new DamageBreakdown(0, 0, 0), zero);

        // Full shield absorption (shield 50, raw 30 -> 30 shield, 0 hull)
        DamageBreakdown fullShield = model.CalculateDamage(30, HitPoints.Full(50).Value).Value;
        Assert.Equal(new DamageBreakdown(30, 0, 30), fullShield);

        // Partial shield absorption with overflow (shield 20, raw 50 -> 20 shield, 30 hull)
        DamageBreakdown overflow = model.CalculateDamage(50, HitPoints.Create(20, 50).Value).Value;
        Assert.Equal(new DamageBreakdown(20, 30, 50), overflow);

        // Zero shield -> all damage goes to hull
        DamageBreakdown hullOnly = model.CalculateDamage(50, HitPoints.Create(0, 50).Value).Value;
        Assert.Equal(new DamageBreakdown(0, 50, 50), hullOnly);
    }

    [Fact]
    public void ShieldFirstDamageModel_WithPenetrationAndMultipliers_ShouldCalculateAndApplyToShip()
    {
        FixedTimeProvider clock = new(BaseTime);
        DamageModelConfig piercingConfig = DamageModelConfig.Create(2.0, 1.5, 0.2).Value;
        ShieldFirstDamageModel model = ShieldFirstDamageModel.Create(piercingConfig, clock).Value;

        // raw 100 -> 20 direct hull, 80 shield-targeted * 2.0 = 160 scaled shield damage
        // shield has 80 -> absorbs 80 (half of 160), so 40 raw overflows to hull -> (20 + 40) * 1.5 = 90 hull
        DamageBreakdown breakdown = model.CalculateDamage(100, HitPoints.Create(80, 100).Value).Value;
        Assert.Equal(80, breakdown.ShieldDamage);
        Assert.Equal(90, breakdown.HullDamage);
        Assert.Equal(100, breakdown.RawDamage);

        // Full shield penetration (1.0) bypasses active shields completely
        DamageModelConfig fullBypass = DamageModelConfig.Create(1.0, 1.0, 1.0).Value;
        Assert.True(model.Configure(fullBypass).IsSuccess);
        DamageBreakdown bypassed = model.CalculateDamage(40, HitPoints.Full(100).Value).Value;
        Assert.Equal(new DamageBreakdown(0, 40, 40), bypassed);

        // Integration check with SpaceShip.ApplyDamage(shieldDamage, hullDamage)
        ShipClass shipClass = ShipClass.Create(
            ShipClassId.Create("frigate"),
            "Frigate",
            maxHull: 100,
            maxShield: 80,
            speed: 5.0,
            hitboxRadius: 2.0,
            baseFuelCapacity: 20,
            baseAmmoCapacity: 5).Value.Publish().Value;

        SpaceShip ship = SpaceShip.Create(
            ShipId.New(),
            FleetId.New(),
            shipClass,
            Vector2D.Zero,
            DiscreteAngle.Create(0, 8).Value,
            clock).Value;

        Assert.True(ship.ApplyDamage(breakdown.ShieldDamage, breakdown.HullDamage).IsSuccess);
        Assert.Equal(0, ship.Shield.Current);
        Assert.Equal(10, ship.Hull.Current);
        Assert.True(ship.IsAlive);
    }

    [Fact]
    public void DamageModel_OverflowClampingJsonRoundTripValidationAndEncapsulation_ShouldHold()
    {
        JsonSerializerOptions options = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault };
        FixedTimeProvider clock = new(BaseTime);

        // Overflow-safe extreme multipliers must clamp to int.MaxValue instead of wrapping negative
        DamageModelConfig extreme = DamageModelConfig.Create(1e308, 1e308, 0.0).Value;
        ShieldFirstDamageModel extremeModel = ShieldFirstDamageModel.Create(extreme, clock).Value;
        Assert.IsType<ReadOnlyCollection<SpaceBattle.Contracts.Events.IDomainEvent>>(extremeModel.DomainEvents);

        DamageBreakdown withShield = extremeModel.CalculateDamage(int.MaxValue, HitPoints.Full(50).Value).Value;
        Assert.Equal(50, withShield.ShieldDamage);
        Assert.Equal(int.MaxValue, withShield.HullDamage);
        Assert.Equal(int.MaxValue, withShield.RawDamage);

        DamageBreakdown noShield = extremeModel.CalculateDamage(int.MaxValue, HitPoints.Create(0, 50).Value).Value;
        Assert.Equal(0, noShield.ShieldDamage);
        Assert.Equal(int.MaxValue, noShield.HullDamage);

        // JSON round-trip for DamageModelConfig, DamageBreakdown, DamageModelConfiguredEvent
        DamageModelConfig config = DamageModelConfig.Standard;
        Assert.Equal(config, JsonSerializer.Deserialize<DamageModelConfig>(
            JsonSerializer.Serialize(config, options), options));
        Assert.Throws<JsonException>(() => JsonSerializer.Serialize(default(DamageModelConfig), options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<DamageModelConfig>(
            "{\"ShieldMultiplier\":0,\"HullMultiplier\":1,\"ShieldPenetrationRatio\":0}", options));

        DamageBreakdown zeroBreakdown = new(0, 0, 0);
        Assert.Equal(zeroBreakdown, JsonSerializer.Deserialize<DamageBreakdown>(
            JsonSerializer.Serialize(zeroBreakdown, options), options));

        Guid eventId = Guid.NewGuid();
        DateTimeOffset offsetTime = new(2026, 12, 5, 13, 0, 0, TimeSpan.FromHours(3));
        DamageModelConfiguredEvent evt = new(eventId, offsetTime, config);
        Assert.Equal(TimeSpan.Zero, evt.OccurredAtUtc.Offset);
        Assert.Equal(evt, JsonSerializer.Deserialize<DamageModelConfiguredEvent>(
            JsonSerializer.Serialize(evt, options), options));

        Assert.Throws<ArgumentException>(() => new DamageModelConfiguredEvent(Guid.Empty, offsetTime, config));
        Assert.Throws<ArgumentException>(() => new DamageModelConfiguredEvent(eventId, default, config));
        Assert.Throws<ArgumentException>(() => new DamageModelConfiguredEvent(eventId, offsetTime, default));
    }
}
