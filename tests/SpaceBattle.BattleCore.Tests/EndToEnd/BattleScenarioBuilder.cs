using SpaceBattle.BattleCore.Abstractions;
using SpaceBattle.BattleCore.Catalogs;
using SpaceBattle.BattleCore.Damage;
using SpaceBattle.BattleCore.Entities;
using SpaceBattle.BattleCore.Extensions;
using SpaceBattle.BattleCore.Policies;
using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.BattleCore.Session;
using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.BattleCore.Tests.EndToEnd;

/// <summary>
/// Test Data Builder for assembling deterministic end-to-end <see cref="BattleSession"/> scenarios
/// across all Context 3 Event Storming flows (3.1-3.12).
/// </summary>
internal sealed class BattleScenarioBuilder
{
    private static readonly DateTimeOffset DefaultTimestamp = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    private readonly FixedTimeProvider _clock;
    private readonly ShipClassCatalog _shipClassCatalog;
    private readonly WeaponCatalog _weaponCatalog;

    private SessionId _sessionId = SessionId.Parse("11111111-1111-1111-1111-111111111111");
    private SeasonId _seasonId = SeasonId.Create("2026-S1");
    private SectorBounds _sectorBounds = SectorBounds.CreateFromSize(200.0, 200.0).Value;
    private int _maxTicks = 50;
    private int _seed = 2026;
    private bool _isRated = true;

    private FleetId _firstFleetId = FleetId.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private PlayerId _firstPlayerId = PlayerId.Parse("bbbbbbbb-0000-0000-0000-000000000001");
    private SectorBounds? _firstFleetBounds;
    private readonly List<(ShipId ShipId, ShipClassId ClassId, Vector2D Position, DiscreteAngle Heading)> _firstFleetShips = [];
    private IBotCommandSource _firstBot = ScriptedBotCommandSource.Idle();

    private FleetId _secondFleetId = FleetId.Parse("aaaaaaaa-0000-0000-0000-000000000002");
    private PlayerId _secondPlayerId = PlayerId.Parse("bbbbbbbb-0000-0000-0000-000000000002");
    private SectorBounds? _secondFleetBounds;
    private readonly List<(ShipId ShipId, ShipClassId ClassId, Vector2D Position, DiscreteAngle Heading)> _secondFleetShips = [];
    private IBotCommandSource _secondBot = ScriptedBotCommandSource.Idle();

    private bool _registerSecondFirst;
    private IDamageModel? _damageModel;
    private ISensorVisibilityPolicy? _sensorPolicy;
    private IRuleExecutionPipeline? _rulePipeline;

    public BattleScenarioBuilder()
    {
        _clock = new FixedTimeProvider(DefaultTimestamp);
        _shipClassCatalog = new ShipClassCatalog(_clock);
        _weaponCatalog = new WeaponCatalog(_clock);
    }

    public FixedTimeProvider Clock => _clock;

    public ShipClassCatalog ShipClassCatalog => _shipClassCatalog;

    public WeaponCatalog WeaponCatalog => _weaponCatalog;

    public BattleScenarioBuilder WithSession(
        SessionId sessionId,
        SeasonId seasonId,
        SectorBounds sectorBounds,
        int maxTicks = 50,
        int seed = 2026,
        bool isRated = true)
    {
        _sessionId = sessionId;
        _seasonId = seasonId;
        _sectorBounds = sectorBounds;
        _maxTicks = maxTicks;
        _seed = seed;
        _isRated = isRated;
        return this;
    }

    public BattleScenarioBuilder WithShipClass(
        string id,
        string name,
        int maxHull,
        int maxShield,
        double speed,
        double hitboxRadius,
        int baseFuelCapacity = 100,
        int baseAmmoCapacity = 20)
    {
        ShipClass shipClass = ShipClass.Create(
            ShipClassId.Create(id),
            name,
            maxHull,
            maxShield,
            speed,
            hitboxRadius,
            baseFuelCapacity,
            baseAmmoCapacity).Value;

        _ = _shipClassCatalog.RegisterAndPublish(shipClass).Value;
        return this;
    }

    public BattleScenarioBuilder WithWeapon(
        string id,
        string name,
        int damage,
        double missileSpeed,
        double blastRadius,
        int cooldownTicks = 0)
    {
        WeaponType weapon = WeaponType.Create(
            WeaponTypeId.Create(id),
            name,
            damage,
            missileSpeed,
            blastRadius,
            cooldownTicks).Value;

        _ = _weaponCatalog.RegisterAndPublish(weapon).Value;
        return this;
    }

    public BattleScenarioBuilder WithFirstFleet(
        FleetId fleetId,
        PlayerId playerId,
        IBotCommandSource bot,
        SectorBounds? overrideBounds = null)
    {
        _firstFleetId = fleetId;
        _firstPlayerId = playerId;
        _firstBot = bot;
        _firstFleetBounds = overrideBounds;
        return this;
    }

    public BattleScenarioBuilder WithSecondFleet(
        FleetId fleetId,
        PlayerId playerId,
        IBotCommandSource bot,
        SectorBounds? overrideBounds = null)
    {
        _secondFleetId = fleetId;
        _secondPlayerId = playerId;
        _secondBot = bot;
        _secondFleetBounds = overrideBounds;
        return this;
    }

    public BattleScenarioBuilder AddFirstFleetShip(
        ShipId shipId,
        string shipClassId,
        double x,
        double y,
        int direction,
        int directionsNumber = DiscreteAngle.DefaultDirectionsNumber)
    {
        _firstFleetShips.Add((
            shipId,
            ShipClassId.Create(shipClassId),
            Vector2D.Create(x, y).Value,
            DiscreteAngle.Create(direction, directionsNumber).Value));
        return this;
    }

    public BattleScenarioBuilder AddSecondFleetShip(
        ShipId shipId,
        string shipClassId,
        double x,
        double y,
        int direction,
        int directionsNumber = DiscreteAngle.DefaultDirectionsNumber)
    {
        _secondFleetShips.Add((
            shipId,
            ShipClassId.Create(shipClassId),
            Vector2D.Create(x, y).Value,
            DiscreteAngle.Create(direction, directionsNumber).Value));
        return this;
    }

    public BattleScenarioBuilder RegisterSecondParticipantFirst(bool reversed = true)
    {
        _registerSecondFirst = reversed;
        return this;
    }

    public BattleScenarioBuilder WithDamageModel(IDamageModel damageModel)
    {
        _damageModel = damageModel;
        return this;
    }

    public BattleScenarioBuilder WithSensorProfile(double visionRadius, int refreshIntervalTicks)
    {
        SensorProfile profile = SensorProfile.Create(visionRadius, refreshIntervalTicks).Value;
        _sensorPolicy = PeriodicSensorPolicy.Create(profile, _clock).Value;
        return this;
    }

    public BattleScenarioBuilder WithRulePipeline(IRuleExecutionPipeline pipeline)
    {
        _rulePipeline = pipeline;
        return this;
    }

    public BattleSession Build()
    {
        BattleSessionConfig config = BattleSessionConfig.Create(
            _sessionId,
            _seasonId,
            _sectorBounds,
            _maxTicks,
            _seed,
            _isRated).Value;

        FleetComposition firstComposition = BuildComposition(
            _firstFleetId,
            _firstPlayerId,
            _firstFleetBounds ?? _sectorBounds,
            _firstFleetShips);

        FleetComposition secondComposition = BuildComposition(
            _secondFleetId,
            _secondPlayerId,
            _secondFleetBounds ?? _sectorBounds,
            _secondFleetShips);

        BattleFleetParticipant firstParticipant = new(firstComposition, _firstBot);
        BattleFleetParticipant secondParticipant = new(secondComposition, _secondBot);

        BattleSessionPolicies policies = new()
        {
            DamageModel = _damageModel,
            SensorPolicy = _sensorPolicy,
            RulePipeline = _rulePipeline,
        };

        return _registerSecondFirst
            ? BattleSession.Create(config, secondParticipant, firstParticipant, _weaponCatalog, _clock, policies)
            : BattleSession.Create(config, firstParticipant, secondParticipant, _weaponCatalog, _clock, policies);
    }

    private FleetComposition BuildComposition(
        FleetId fleetId,
        PlayerId playerId,
        SectorBounds bounds,
        List<(ShipId ShipId, ShipClassId ClassId, Vector2D Position, DiscreteAngle Heading)> ships)
    {
        FleetCompositionBuilder builder = new();
        _ = builder.ForFleet(fleetId, playerId).WithinBounds(bounds);

        foreach ((ShipId shipId, ShipClassId classId, Vector2D position, DiscreteAngle heading) in ships)
        {
            _ = _shipClassCatalog.TryGet(classId, out ShipClass? shipClass);
            _ = builder.AddShip(shipId, shipClass!, position, heading);
        }

        return builder.Build().Value;
    }
}
