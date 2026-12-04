using SpaceBattle.BattleCore.Catalogs;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Tests;

public sealed class CatalogsTests
{
    private static readonly DateTimeOffset BaseTimestamp = new(2026, 12, 4, 12, 0, 0, TimeSpan.FromHours(3));

    [Fact]
    public void ShipClassId_ShouldSupportCreationComparisonAndEquality()
    {
        ShipClassId alpha = ShipClassId.Create(" alpha ");
        ShipClassId alphaCopy = ShipClassId.Create("alpha");
        ShipClassId beta = ShipClassId.Create("beta");
        ShipClassId empty = default;

        Assert.Equal("alpha", alpha.Value);
        Assert.Equal("alpha", alpha.ToString());
        Assert.False(alpha.IsEmpty);
        Assert.True(empty.IsEmpty);
        Assert.Equal(string.Empty, empty.Value);

        Assert.Equal(alpha, alphaCopy);
        Assert.Equal(alpha.GetHashCode(), alphaCopy.GetHashCode());
        Assert.True(alpha < beta);
        Assert.True(alpha <= beta);
        Assert.True(alpha <= alphaCopy);
        Assert.True(beta > alpha);
        Assert.True(beta >= alpha);
        Assert.True(alpha >= alphaCopy);
        Assert.False(beta < alpha);
        Assert.False(alpha > beta);

        Assert.Throws<ArgumentException>(() => ShipClassId.Create("   "));
    }

    [Fact]
    public void WeaponTypeId_ShouldSupportCreationComparisonAndEquality()
    {
        WeaponTypeId laser = WeaponTypeId.Create(" laser ");
        WeaponTypeId laserCopy = WeaponTypeId.Create("laser");
        WeaponTypeId torpedo = WeaponTypeId.Create("torpedo");
        WeaponTypeId empty = default;

        Assert.Equal("laser", laser.Value);
        Assert.Equal("laser", laser.ToString());
        Assert.False(laser.IsEmpty);
        Assert.True(empty.IsEmpty);
        Assert.Equal(string.Empty, empty.Value);

        Assert.Equal(laser, laserCopy);
        Assert.Equal(laser.GetHashCode(), laserCopy.GetHashCode());
        Assert.True(laser < torpedo);
        Assert.True(laser <= torpedo);
        Assert.True(laser <= laserCopy);
        Assert.True(torpedo > laser);
        Assert.True(torpedo >= laser);
        Assert.True(laser >= laserCopy);
        Assert.False(torpedo < laser);
        Assert.False(laser > torpedo);

        Assert.Throws<ArgumentException>(() => WeaponTypeId.Create(" "));
    }

    [Fact]
    public void ShipClass_CreateAndPublish_ShouldValidateSpecsAndLifecycle()
    {
        ShipClassId id = ShipClassId.Create("corvette");
        DomainResult<ShipClass> created = ShipClass.Create(
            id,
            " Light Corvette ",
            maxHull: 100,
            maxShield: 0,
            speed: 5.0,
            hitboxRadius: 2.5,
            baseFuelCapacity: 0,
            baseAmmoCapacity: 0);

        Assert.True(created.IsSuccess);
        ShipClass shipClass = created.Value;
        Assert.Equal(id, shipClass.Id);
        Assert.Equal("Light Corvette", shipClass.Name);
        Assert.Equal(100, shipClass.MaxHull);
        Assert.Equal(0, shipClass.MaxShield);
        Assert.Equal(5.0, shipClass.Speed);
        Assert.Equal(2.5, shipClass.HitboxRadius);
        Assert.Equal(0, shipClass.BaseFuelCapacity);
        Assert.Equal(0, shipClass.BaseAmmoCapacity);
        Assert.Equal(PublicationStatus.Draft, shipClass.Status);
        Assert.False(shipClass.IsPublished);

        Assert.True(shipClass.Publish().IsSuccess);
        Assert.True(shipClass.IsPublished);
        Assert.Equal(PublicationStatus.Published, shipClass.Status);

        DomainResult secondPublish = shipClass.Publish();
        Assert.True(secondPublish.IsFailure);
        Assert.Equal("ShipClass.AlreadyPublished", secondPublish.Error.Code);
    }

    [Fact]
    public void ShipClass_CreateWithInvalidCharacteristics_ShouldFail()
    {
        ShipClassId id = ShipClassId.Create("frigate");

        Assert.Equal("ShipClass.EmptyId", ShipClass.Create(default, "A", 10, 0, 1, 1, 0, 0).Error!.Code);
        Assert.Equal("ShipClass.EmptyName", ShipClass.Create(id, "   ", 10, 0, 1, 1, 0, 0).Error!.Code);
        Assert.Equal("ShipClass.InvalidHull", ShipClass.Create(id, "A", 0, 0, 1, 1, 0, 0).Error!.Code);
        Assert.Equal("ShipClass.InvalidShield", ShipClass.Create(id, "A", 10, -1, 1, 1, 0, 0).Error!.Code);
        Assert.Equal("ShipClass.InvalidSpeed", ShipClass.Create(id, "A", 10, 0, 0, 1, 0, 0).Error!.Code);
        Assert.Equal("ShipClass.InvalidSpeed", ShipClass.Create(id, "A", 10, 0, double.NaN, 1, 0, 0).Error!.Code);
        Assert.Equal("ShipClass.InvalidHitboxRadius", ShipClass.Create(id, "A", 10, 0, 1, 0, 0, 0).Error!.Code);
        Assert.Equal("ShipClass.InvalidHitboxRadius", ShipClass.Create(id, "A", 10, 0, 1, double.PositiveInfinity, 0, 0).Error!.Code);
        Assert.Equal("ShipClass.InvalidFuelCapacity", ShipClass.Create(id, "A", 10, 0, 1, 1, -1, 0).Error!.Code);
        Assert.Equal("ShipClass.InvalidAmmoCapacity", ShipClass.Create(id, "A", 10, 0, 1, 1, 0, -1).Error!.Code);
    }

    [Fact]
    public void WeaponType_CreateAndPublish_ShouldValidateSpecsAndLifecycle()
    {
        WeaponTypeId id = WeaponTypeId.Create("torpedo");
        DomainResult<WeaponType> created = WeaponType.Create(
            id,
            " Heavy Torpedo ",
            damage: 45,
            missileSpeed: 12.0,
            blastRadius: 1.5,
            cooldownTicks: 0);

        Assert.True(created.IsSuccess);
        WeaponType weapon = created.Value;
        Assert.Equal(id, weapon.Id);
        Assert.Equal("Heavy Torpedo", weapon.Name);
        Assert.Equal(45, weapon.Damage);
        Assert.Equal(12.0, weapon.MissileSpeed);
        Assert.Equal(1.5, weapon.BlastRadius);
        Assert.Equal(0, weapon.CooldownTicks);
        Assert.Equal(PublicationStatus.Draft, weapon.Status);
        Assert.False(weapon.IsPublished);

        Assert.True(weapon.Publish().IsSuccess);
        Assert.True(weapon.IsPublished);

        DomainResult secondPublish = weapon.Publish();
        Assert.True(secondPublish.IsFailure);
        Assert.Equal("WeaponType.AlreadyPublished", secondPublish.Error.Code);
    }

    [Fact]
    public void WeaponType_CreateWithInvalidCharacteristics_ShouldFail()
    {
        WeaponTypeId id = WeaponTypeId.Create("torpedo");

        Assert.Equal("WeaponType.EmptyId", WeaponType.Create(default, "W", 10, 5, 1, 0).Error!.Code);
        Assert.Equal("WeaponType.EmptyName", WeaponType.Create(id, "  ", 10, 5, 1, 0).Error!.Code);
        Assert.Equal("WeaponType.InvalidDamage", WeaponType.Create(id, "W", 0, 5, 1, 0).Error!.Code);
        Assert.Equal("WeaponType.InvalidMissileSpeed", WeaponType.Create(id, "W", 10, 0, 1, 0).Error!.Code);
        Assert.Equal("WeaponType.InvalidMissileSpeed", WeaponType.Create(id, "W", 10, double.NaN, 1, 0).Error!.Code);
        Assert.Equal("WeaponType.InvalidBlastRadius", WeaponType.Create(id, "W", 10, 5, 0, 0).Error!.Code);
        Assert.Equal("WeaponType.InvalidBlastRadius", WeaponType.Create(id, "W", 10, 5, double.PositiveInfinity, 0).Error!.Code);
        Assert.Equal("WeaponType.InvalidCooldown", WeaponType.Create(id, "W", 10, 5, 1, -1).Error!.Code);
    }

    [Fact]
    public void CatalogEvents_ShouldValidateArgumentsAndNormalizeUtc()
    {
        ShipClassId shipId = ShipClassId.Create("scout");
        WeaponTypeId weaponId = WeaponTypeId.Create("plasma");
        Guid eventId = Guid.NewGuid();

        ShipClassRegisteredEvent shipReg = new(eventId, BaseTimestamp, shipId, " Scout ");
        Assert.Equal(eventId, shipReg.EventId);
        Assert.Equal(TimeSpan.Zero, shipReg.OccurredAtUtc.Offset);
        Assert.Equal(shipId, shipReg.ShipClassId);
        Assert.Equal("Scout", shipReg.Name);

        ShipClassPublishedEvent shipPub = new(eventId, BaseTimestamp, shipId, " Scout ");
        Assert.Equal(eventId, shipPub.EventId);
        Assert.Equal(TimeSpan.Zero, shipPub.OccurredAtUtc.Offset);
        Assert.Equal(shipId, shipPub.ShipClassId);
        Assert.Equal("Scout", shipPub.Name);

        WeaponTypeRegisteredEvent weaponReg = new(eventId, BaseTimestamp, weaponId, " Plasma ");
        Assert.Equal(eventId, weaponReg.EventId);
        Assert.Equal(TimeSpan.Zero, weaponReg.OccurredAtUtc.Offset);
        Assert.Equal(weaponId, weaponReg.WeaponTypeId);
        Assert.Equal("Plasma", weaponReg.Name);

        WeaponTypePublishedEvent weaponPub = new(eventId, BaseTimestamp, weaponId, " Plasma ");
        Assert.Equal(eventId, weaponPub.EventId);
        Assert.Equal(TimeSpan.Zero, weaponPub.OccurredAtUtc.Offset);
        Assert.Equal(weaponId, weaponPub.WeaponTypeId);
        Assert.Equal("Plasma", weaponPub.Name);

        Assert.Throws<ArgumentException>(() => new ShipClassRegisteredEvent(Guid.Empty, BaseTimestamp, shipId, "S"));
        Assert.Throws<ArgumentException>(() => new ShipClassRegisteredEvent(eventId, BaseTimestamp, default, "S"));
        Assert.Throws<ArgumentException>(() => new ShipClassRegisteredEvent(eventId, BaseTimestamp, shipId, " "));

        Assert.Throws<ArgumentException>(() => new ShipClassPublishedEvent(Guid.Empty, BaseTimestamp, shipId, "S"));
        Assert.Throws<ArgumentException>(() => new ShipClassPublishedEvent(eventId, BaseTimestamp, default, "S"));
        Assert.Throws<ArgumentException>(() => new ShipClassPublishedEvent(eventId, BaseTimestamp, shipId, " "));

        Assert.Throws<ArgumentException>(() => new WeaponTypeRegisteredEvent(Guid.Empty, BaseTimestamp, weaponId, "W"));
        Assert.Throws<ArgumentException>(() => new WeaponTypeRegisteredEvent(eventId, BaseTimestamp, default, "W"));
        Assert.Throws<ArgumentException>(() => new WeaponTypeRegisteredEvent(eventId, BaseTimestamp, weaponId, " "));

        Assert.Throws<ArgumentException>(() => new WeaponTypePublishedEvent(Guid.Empty, BaseTimestamp, weaponId, "W"));
        Assert.Throws<ArgumentException>(() => new WeaponTypePublishedEvent(eventId, BaseTimestamp, default, "W"));
        Assert.Throws<ArgumentException>(() => new WeaponTypePublishedEvent(eventId, BaseTimestamp, weaponId, " "));
    }

    [Fact]
    public void ShipClassCatalog_ShouldRegisterPublishQueryAndEmitEventsDeterministically()
    {
        Assert.Throws<ArgumentNullException>(() => new ShipClassCatalog(null!));

        FixedTimeProvider clock = new(BaseTimestamp);
        ShipClassCatalog catalog = new(clock);

        Assert.Throws<ArgumentNullException>(() => catalog.Register(null!));

        ShipClass cruiser = ShipClass.Create(ShipClassId.Create("z-cruiser"), "Cruiser", 200, 100, 4.0, 3.0, 50, 10).Value;
        ShipClass scout = ShipClass.Create(ShipClassId.Create("a-scout"), "Scout", 80, 40, 8.0, 1.5, 40, 6).Value;

        Assert.True(catalog.Register(cruiser).IsSuccess);
        Assert.Equal("ShipClassCatalog.DuplicateId", catalog.Register(cruiser).Error!.Code);

        ShipClass prePublished = ShipClass.Create(ShipClassId.Create("pre"), "Pre", 50, 0, 2.0, 1.0, 10, 2).Value;
        prePublished.Publish();
        Assert.Equal("ShipClassCatalog.AlreadyPublished", catalog.Register(prePublished).Error!.Code);

        Assert.Equal("ShipClassCatalog.NotFound", catalog.Publish(ShipClassId.Create("missing")).Error!.Code);
        Assert.True(catalog.Publish(cruiser.Id).IsSuccess);
        Assert.Equal("ShipClass.AlreadyPublished", catalog.Publish(cruiser.Id).Error!.Code);

        Assert.True(catalog.RegisterAndPublish(scout).IsSuccess);
        Assert.Equal("ShipClassCatalog.AlreadyPublished", catalog.RegisterAndPublish(scout).Error!.Code);

        Assert.True(catalog.TryGet(scout.Id, out ShipClass? fetched));
        Assert.Same(scout, fetched);
        Assert.False(catalog.TryGet(ShipClassId.Create("none"), out _));

        IReadOnlyList<ShipClass> all = catalog.GetAll();
        Assert.Equal([scout.Id, cruiser.Id], all.Select(static s => s.Id).ToArray());

        ShipClass draftOnly = ShipClass.Create(ShipClassId.Create("m-draft"), "Draft", 60, 20, 3.0, 1.5, 20, 4).Value;
        Assert.True(catalog.Register(draftOnly).IsSuccess);
        Assert.Equal([scout.Id, cruiser.Id], catalog.GetPublished().Select(static s => s.Id).ToArray());

        Assert.Equal(5, catalog.DomainEvents.Count);
        Assert.IsType<ShipClassRegisteredEvent>(catalog.DomainEvents[0]);
        Assert.IsType<ShipClassPublishedEvent>(catalog.DomainEvents[1]);
        Assert.IsType<ShipClassRegisteredEvent>(catalog.DomainEvents[2]);
        Assert.IsType<ShipClassPublishedEvent>(catalog.DomainEvents[3]);
        Assert.IsType<ShipClassRegisteredEvent>(catalog.DomainEvents[4]);

        catalog.ClearDomainEvents();
        Assert.Empty(catalog.DomainEvents);
    }

    [Fact]
    public void WeaponCatalog_ShouldRegisterPublishQueryAndEmitEventsDeterministically()
    {
        Assert.Throws<ArgumentNullException>(() => new WeaponCatalog(null!));

        FixedTimeProvider clock = new(BaseTimestamp);
        WeaponCatalog catalog = new(clock);

        Assert.Throws<ArgumentNullException>(() => catalog.Register(null!));

        WeaponType torpedo = WeaponType.Create(WeaponTypeId.Create("z-torpedo"), "Torpedo", 50, 10.0, 2.0, 3).Value;
        WeaponType missile = WeaponType.Create(WeaponTypeId.Create("a-missile"), "Missile", 25, 16.0, 1.0, 1).Value;

        Assert.True(catalog.Register(torpedo).IsSuccess);
        Assert.Equal("WeaponCatalog.DuplicateId", catalog.Register(torpedo).Error!.Code);

        WeaponType prePublished = WeaponType.Create(WeaponTypeId.Create("pre"), "Pre", 10, 5.0, 1.0, 0).Value;
        prePublished.Publish();
        Assert.Equal("WeaponCatalog.AlreadyPublished", catalog.Register(prePublished).Error!.Code);

        Assert.Equal("WeaponCatalog.NotFound", catalog.Publish(WeaponTypeId.Create("missing")).Error!.Code);
        Assert.True(catalog.Publish(torpedo.Id).IsSuccess);
        Assert.Equal("WeaponType.AlreadyPublished", catalog.Publish(torpedo.Id).Error!.Code);

        Assert.True(catalog.RegisterAndPublish(missile).IsSuccess);
        Assert.Equal("WeaponCatalog.AlreadyPublished", catalog.RegisterAndPublish(missile).Error!.Code);

        Assert.True(catalog.TryGet(missile.Id, out WeaponType? fetched));
        Assert.Same(missile, fetched);
        Assert.False(catalog.TryGet(WeaponTypeId.Create("none"), out _));

        IReadOnlyList<WeaponType> all = catalog.GetAll();
        Assert.Equal([missile.Id, torpedo.Id], all.Select(static w => w.Id).ToArray());

        WeaponType draftOnly = WeaponType.Create(WeaponTypeId.Create("m-draft"), "Draft", 15, 8.0, 1.0, 2).Value;
        Assert.True(catalog.Register(draftOnly).IsSuccess);
        Assert.Equal([missile.Id, torpedo.Id], catalog.GetPublished().Select(static w => w.Id).ToArray());

        Assert.Equal(5, catalog.DomainEvents.Count);
        Assert.IsType<WeaponTypeRegisteredEvent>(catalog.DomainEvents[0]);
        Assert.IsType<WeaponTypePublishedEvent>(catalog.DomainEvents[1]);
        Assert.IsType<WeaponTypeRegisteredEvent>(catalog.DomainEvents[2]);
        Assert.IsType<WeaponTypePublishedEvent>(catalog.DomainEvents[3]);
        Assert.IsType<WeaponTypeRegisteredEvent>(catalog.DomainEvents[4]);

        catalog.ClearDomainEvents();
        Assert.Empty(catalog.DomainEvents);
    }
}
