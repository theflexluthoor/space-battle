using System.Text.Json;
using SpaceBattle.BattleCore.Catalogs;
using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Tests;

public sealed class CatalogsTests
{
    private static readonly DateTimeOffset BaseTimestamp = new(2026, 12, 4, 12, 0, 0, TimeSpan.FromHours(3));
    private static readonly DateTimeOffset BaseUtcTimestamp = new(2026, 12, 4, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ShipClassId_ShouldSupportCreationOrdinalComparisonAndJsonRoundTrip()
    {
        ShipClassId upper = ShipClassId.Create("Alpha");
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
        Assert.NotEqual(upper, alpha);
        Assert.Equal(alpha.GetHashCode(), alphaCopy.GetHashCode());
        Assert.True(upper < alpha);
        Assert.True(alpha < beta);
        Assert.True(alpha <= beta);
        Assert.True(alpha <= alphaCopy);
        Assert.True(beta > alpha);
        Assert.True(beta >= alpha);
        Assert.True(alpha >= alphaCopy);
        Assert.False(beta < alpha);
        Assert.False(alpha > beta);

        Assert.Throws<ArgumentNullException>(() => ShipClassId.Create(null!));
        Assert.Throws<ArgumentException>(() => ShipClassId.Create("   "));

        string json = JsonSerializer.Serialize(alpha);
        Assert.Equal("\"alpha\"", json);
        Assert.Equal(alpha, JsonSerializer.Deserialize<ShipClassId>(json));

        Dictionary<ShipClassId, int> map = new() { [alpha] = 10 };
        Dictionary<ShipClassId, int>? restoredMap =
            JsonSerializer.Deserialize<Dictionary<ShipClassId, int>>(JsonSerializer.Serialize(map));
        Assert.NotNull(restoredMap);
        Assert.Equal(10, restoredMap[alpha]);

        Assert.Throws<JsonException>(() => JsonSerializer.Serialize(default(ShipClassId)));
        Assert.Throws<JsonException>(() => JsonSerializer.Serialize(new Dictionary<ShipClassId, int> { [default] = 1 }));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ShipClassId>("123"));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ShipClassId>("\"   \""));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Dictionary<ShipClassId, int>>("{\"   \":1}"));
    }

    [Fact]
    public void WeaponTypeId_ShouldSupportCreationOrdinalComparisonAndJsonRoundTrip()
    {
        WeaponTypeId upper = WeaponTypeId.Create("Laser");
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
        Assert.NotEqual(upper, laser);
        Assert.Equal(laser.GetHashCode(), laserCopy.GetHashCode());
        Assert.True(upper < laser);
        Assert.True(laser < torpedo);
        Assert.True(laser <= torpedo);
        Assert.True(laser <= laserCopy);
        Assert.True(torpedo > laser);
        Assert.True(torpedo >= laser);
        Assert.True(laser >= laserCopy);
        Assert.False(torpedo < laser);
        Assert.False(laser > torpedo);

        Assert.Throws<ArgumentNullException>(() => WeaponTypeId.Create(null!));
        Assert.Throws<ArgumentException>(() => WeaponTypeId.Create(" "));

        string json = JsonSerializer.Serialize(laser);
        Assert.Equal("\"laser\"", json);
        Assert.Equal(laser, JsonSerializer.Deserialize<WeaponTypeId>(json));

        Dictionary<WeaponTypeId, int> map = new() { [laser] = 7 };
        Dictionary<WeaponTypeId, int>? restoredMap =
            JsonSerializer.Deserialize<Dictionary<WeaponTypeId, int>>(JsonSerializer.Serialize(map));
        Assert.NotNull(restoredMap);
        Assert.Equal(7, restoredMap[laser]);

        Assert.Throws<JsonException>(() => JsonSerializer.Serialize(default(WeaponTypeId)));
        Assert.Throws<JsonException>(() => JsonSerializer.Serialize(new Dictionary<WeaponTypeId, int> { [default] = 1 }));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<WeaponTypeId>("123"));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<WeaponTypeId>("\" \""));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Dictionary<WeaponTypeId, int>>("{\" \":1}"));
    }

    [Fact]
    public void ShipClass_CreatePublishAndJsonRoundTrip_ShouldBeImmutableAndValidateSpecs()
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
        ShipClass draft = created.Value;
        Assert.Equal(id, draft.Id);
        Assert.Equal("Light Corvette", draft.Name);
        Assert.Equal(100, draft.MaxHull);
        Assert.Equal(0, draft.MaxShield);
        Assert.Equal(5.0, draft.Speed);
        Assert.Equal(2.5, draft.HitboxRadius);
        Assert.Equal(0, draft.BaseFuelCapacity);
        Assert.Equal(0, draft.BaseAmmoCapacity);
        Assert.Equal(PublicationStatus.Draft, draft.Status);
        Assert.False(draft.IsPublished);

        DomainResult<ShipClass> publishedResult = draft.Publish();
        Assert.True(publishedResult.IsSuccess);
        Assert.False(draft.IsPublished);

        ShipClass published = publishedResult.Value;
        Assert.True(published.IsPublished);
        Assert.Equal(PublicationStatus.Published, published.Status);
        Assert.Equal(draft.Name, published.Name);

        DomainResult<ShipClass> secondPublish = published.Publish();
        Assert.True(secondPublish.IsFailure);
        Assert.Equal("ShipClass.AlreadyPublished", secondPublish.Error.Code);

        string draftJson = JsonSerializer.Serialize(draft);
        Assert.DoesNotContain("IsPublished", draftJson, StringComparison.Ordinal);
        ShipClass? restoredDraft = JsonSerializer.Deserialize<ShipClass>(draftJson);
        Assert.NotNull(restoredDraft);
        Assert.Equal(PublicationStatus.Draft, restoredDraft.Status);
        Assert.Equal(draft.Id, restoredDraft.Id);
        Assert.Equal(draft.Name, restoredDraft.Name);

        string publishedJson = JsonSerializer.Serialize(published);
        ShipClass? restoredPublished = JsonSerializer.Deserialize<ShipClass>(publishedJson);
        Assert.NotNull(restoredPublished);
        Assert.True(restoredPublished.IsPublished);
        Assert.Equal(published.MaxHull, restoredPublished.MaxHull);

        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ShipClass>("{}"));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ShipClass>(
            """{"Id":"corvette","Name":"C","MaxHull":100,"MaxShield":0,"Speed":5,"HitboxRadius":2,"BaseFuelCapacity":0,"BaseAmmoCapacity":0,"Status":99}"""));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ShipClass>(
            """{"Id":"corvette","Name":"C","MaxHull":0,"MaxShield":0,"Speed":5,"HitboxRadius":2,"BaseFuelCapacity":0,"BaseAmmoCapacity":0,"Status":0}"""));
    }

    [Fact]
    public void ShipClass_CreateWithInvalidCharacteristics_ShouldFail()
    {
        ShipClassId id = ShipClassId.Create("frigate");

        Assert.Equal("ShipClass.EmptyId", ShipClass.Create(default, "A", 10, 0, 1, 1, 0, 0).Error!.Code);
        Assert.Equal("ShipClass.EmptyName", ShipClass.Create(id, null!, 10, 0, 1, 1, 0, 0).Error!.Code);
        Assert.Equal("ShipClass.EmptyName", ShipClass.Create(id, "   ", 10, 0, 1, 1, 0, 0).Error!.Code);
        Assert.Equal("ShipClass.InvalidHull", ShipClass.Create(id, "A", 0, 0, 1, 1, 0, 0).Error!.Code);
        Assert.Equal("ShipClass.InvalidHull", ShipClass.Create(id, "A", -5, 0, 1, 1, 0, 0).Error!.Code);
        Assert.Equal("ShipClass.InvalidShield", ShipClass.Create(id, "A", 10, -1, 1, 1, 0, 0).Error!.Code);
        Assert.Equal("ShipClass.InvalidSpeed", ShipClass.Create(id, "A", 10, 0, 0, 1, 0, 0).Error!.Code);
        Assert.Equal("ShipClass.InvalidSpeed", ShipClass.Create(id, "A", 10, 0, -2, 1, 0, 0).Error!.Code);
        Assert.Equal("ShipClass.InvalidSpeed", ShipClass.Create(id, "A", 10, 0, double.NaN, 1, 0, 0).Error!.Code);
        Assert.Equal("ShipClass.InvalidSpeed", ShipClass.Create(id, "A", 10, 0, double.NegativeInfinity, 1, 0, 0).Error!.Code);
        Assert.Equal("ShipClass.InvalidHitboxRadius", ShipClass.Create(id, "A", 10, 0, 1, 0, 0, 0).Error!.Code);
        Assert.Equal("ShipClass.InvalidHitboxRadius", ShipClass.Create(id, "A", 10, 0, 1, -1, 0, 0).Error!.Code);
        Assert.Equal("ShipClass.InvalidHitboxRadius", ShipClass.Create(id, "A", 10, 0, 1, double.PositiveInfinity, 0, 0).Error!.Code);
        Assert.Equal("ShipClass.InvalidFuelCapacity", ShipClass.Create(id, "A", 10, 0, 1, 1, -1, 0).Error!.Code);
        Assert.Equal("ShipClass.InvalidAmmoCapacity", ShipClass.Create(id, "A", 10, 0, 1, 1, 0, -1).Error!.Code);
    }

    [Fact]
    public void WeaponType_CreatePublishAndJsonRoundTrip_ShouldBeImmutableAndValidateSpecs()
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
        WeaponType draft = created.Value;
        Assert.Equal(id, draft.Id);
        Assert.Equal("Heavy Torpedo", draft.Name);
        Assert.Equal(45, draft.Damage);
        Assert.Equal(12.0, draft.MissileSpeed);
        Assert.Equal(1.5, draft.BlastRadius);
        Assert.Equal(0, draft.CooldownTicks);
        Assert.Equal(PublicationStatus.Draft, draft.Status);
        Assert.False(draft.IsPublished);

        DomainResult<WeaponType> publishedResult = draft.Publish();
        Assert.True(publishedResult.IsSuccess);
        Assert.False(draft.IsPublished);

        WeaponType published = publishedResult.Value;
        Assert.True(published.IsPublished);

        DomainResult<WeaponType> secondPublish = published.Publish();
        Assert.True(secondPublish.IsFailure);
        Assert.Equal("WeaponType.AlreadyPublished", secondPublish.Error.Code);

        string draftJson = JsonSerializer.Serialize(draft);
        Assert.DoesNotContain("IsPublished", draftJson, StringComparison.Ordinal);
        WeaponType? restoredDraft = JsonSerializer.Deserialize<WeaponType>(draftJson);
        Assert.NotNull(restoredDraft);
        Assert.Equal(PublicationStatus.Draft, restoredDraft.Status);

        string publishedJson = JsonSerializer.Serialize(published);
        WeaponType? restoredPublished = JsonSerializer.Deserialize<WeaponType>(publishedJson);
        Assert.NotNull(restoredPublished);
        Assert.True(restoredPublished.IsPublished);
        Assert.Equal(published.Damage, restoredPublished.Damage);

        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<WeaponType>("{}"));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<WeaponType>(
            """{"Id":"torpedo","Name":"T","Damage":45,"MissileSpeed":12,"BlastRadius":1.5,"CooldownTicks":0,"Status":99}"""));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<WeaponType>(
            """{"Id":"torpedo","Name":"T","Damage":0,"MissileSpeed":12,"BlastRadius":1.5,"CooldownTicks":0,"Status":0}"""));
    }

    [Fact]
    public void WeaponType_CreateWithInvalidCharacteristics_ShouldFail()
    {
        WeaponTypeId id = WeaponTypeId.Create("torpedo");

        Assert.Equal("WeaponType.EmptyId", WeaponType.Create(default, "W", 10, 5, 1, 0).Error!.Code);
        Assert.Equal("WeaponType.EmptyName", WeaponType.Create(id, null!, 10, 5, 1, 0).Error!.Code);
        Assert.Equal("WeaponType.EmptyName", WeaponType.Create(id, "  ", 10, 5, 1, 0).Error!.Code);
        Assert.Equal("WeaponType.InvalidDamage", WeaponType.Create(id, "W", 0, 5, 1, 0).Error!.Code);
        Assert.Equal("WeaponType.InvalidDamage", WeaponType.Create(id, "W", -10, 5, 1, 0).Error!.Code);
        Assert.Equal("WeaponType.InvalidMissileSpeed", WeaponType.Create(id, "W", 10, 0, 1, 0).Error!.Code);
        Assert.Equal("WeaponType.InvalidMissileSpeed", WeaponType.Create(id, "W", 10, -5, 1, 0).Error!.Code);
        Assert.Equal("WeaponType.InvalidMissileSpeed", WeaponType.Create(id, "W", 10, double.NaN, 1, 0).Error!.Code);
        Assert.Equal("WeaponType.InvalidMissileSpeed", WeaponType.Create(id, "W", 10, double.NegativeInfinity, 1, 0).Error!.Code);
        Assert.Equal("WeaponType.InvalidBlastRadius", WeaponType.Create(id, "W", 10, 5, 0, 0).Error!.Code);
        Assert.Equal("WeaponType.InvalidBlastRadius", WeaponType.Create(id, "W", 10, 5, -1, 0).Error!.Code);
        Assert.Equal("WeaponType.InvalidBlastRadius", WeaponType.Create(id, "W", 10, 5, double.PositiveInfinity, 0).Error!.Code);
        Assert.Equal("WeaponType.InvalidCooldown", WeaponType.Create(id, "W", 10, 5, 1, -1).Error!.Code);
    }

    [Fact]
    public void CatalogEvents_ShouldValidateArgumentsNormalizeUtcAndRoundTripJson()
    {
        ShipClassId shipId = ShipClassId.Create("scout");
        WeaponTypeId weaponId = WeaponTypeId.Create("plasma");
        Guid eventId = Guid.NewGuid();

        ShipClassRegisteredEvent shipReg = new(eventId, BaseTimestamp, shipId, " Scout ");
        Assert.Equal(eventId, shipReg.EventId);
        Assert.Equal(TimeSpan.Zero, shipReg.OccurredAtUtc.Offset);
        Assert.Equal(BaseUtcTimestamp, shipReg.OccurredAtUtc);
        Assert.Equal(shipId, shipReg.ShipClassId);
        Assert.Equal("Scout", shipReg.Name);
        Assert.Equal(shipReg, JsonSerializer.Deserialize<ShipClassRegisteredEvent>(JsonSerializer.Serialize(shipReg)));

        ShipClassPublishedEvent shipPub = new(eventId, BaseTimestamp, shipId, " Scout ");
        Assert.Equal(eventId, shipPub.EventId);
        Assert.Equal(TimeSpan.Zero, shipPub.OccurredAtUtc.Offset);
        Assert.Equal(BaseUtcTimestamp, shipPub.OccurredAtUtc);
        Assert.Equal(shipId, shipPub.ShipClassId);
        Assert.Equal("Scout", shipPub.Name);
        Assert.Equal(shipPub, JsonSerializer.Deserialize<ShipClassPublishedEvent>(JsonSerializer.Serialize(shipPub)));

        WeaponTypeRegisteredEvent weaponReg = new(eventId, BaseTimestamp, weaponId, " Plasma ");
        Assert.Equal(eventId, weaponReg.EventId);
        Assert.Equal(TimeSpan.Zero, weaponReg.OccurredAtUtc.Offset);
        Assert.Equal(BaseUtcTimestamp, weaponReg.OccurredAtUtc);
        Assert.Equal(weaponId, weaponReg.WeaponTypeId);
        Assert.Equal("Plasma", weaponReg.Name);
        Assert.Equal(weaponReg, JsonSerializer.Deserialize<WeaponTypeRegisteredEvent>(JsonSerializer.Serialize(weaponReg)));

        WeaponTypePublishedEvent weaponPub = new(eventId, BaseTimestamp, weaponId, " Plasma ");
        Assert.Equal(eventId, weaponPub.EventId);
        Assert.Equal(TimeSpan.Zero, weaponPub.OccurredAtUtc.Offset);
        Assert.Equal(BaseUtcTimestamp, weaponPub.OccurredAtUtc);
        Assert.Equal(weaponId, weaponPub.WeaponTypeId);
        Assert.Equal("Plasma", weaponPub.Name);
        Assert.Equal(weaponPub, JsonSerializer.Deserialize<WeaponTypePublishedEvent>(JsonSerializer.Serialize(weaponPub)));

        Assert.Throws<ArgumentException>(() => new ShipClassRegisteredEvent(Guid.Empty, BaseTimestamp, shipId, "S"));
        Assert.Throws<ArgumentException>(() => new ShipClassRegisteredEvent(eventId, default, shipId, "S"));
        Assert.Throws<ArgumentException>(() => new ShipClassRegisteredEvent(eventId, BaseTimestamp, default, "S"));
        Assert.Throws<ArgumentException>(() => new ShipClassRegisteredEvent(eventId, BaseTimestamp, shipId, " "));

        Assert.Throws<ArgumentException>(() => new ShipClassPublishedEvent(Guid.Empty, BaseTimestamp, shipId, "S"));
        Assert.Throws<ArgumentException>(() => new ShipClassPublishedEvent(eventId, default, shipId, "S"));
        Assert.Throws<ArgumentException>(() => new ShipClassPublishedEvent(eventId, BaseTimestamp, default, "S"));
        Assert.Throws<ArgumentException>(() => new ShipClassPublishedEvent(eventId, BaseTimestamp, shipId, " "));

        Assert.Throws<ArgumentException>(() => new WeaponTypeRegisteredEvent(Guid.Empty, BaseTimestamp, weaponId, "W"));
        Assert.Throws<ArgumentException>(() => new WeaponTypeRegisteredEvent(eventId, default, weaponId, "W"));
        Assert.Throws<ArgumentException>(() => new WeaponTypeRegisteredEvent(eventId, BaseTimestamp, default, "W"));
        Assert.Throws<ArgumentException>(() => new WeaponTypeRegisteredEvent(eventId, BaseTimestamp, weaponId, " "));

        Assert.Throws<ArgumentException>(() => new WeaponTypePublishedEvent(Guid.Empty, BaseTimestamp, weaponId, "W"));
        Assert.Throws<ArgumentException>(() => new WeaponTypePublishedEvent(eventId, default, weaponId, "W"));
        Assert.Throws<ArgumentException>(() => new WeaponTypePublishedEvent(eventId, BaseTimestamp, default, "W"));
        Assert.Throws<ArgumentException>(() => new WeaponTypePublishedEvent(eventId, BaseTimestamp, weaponId, " "));
    }

    [Fact]
    public void ShipClassCatalog_ShouldRegisterPublishQueryAndEmitImmutableEventsDeterministically()
    {
        Assert.Throws<ArgumentNullException>(() => new ShipClassCatalog(null!));

        FixedTimeProvider clock = new(BaseTimestamp);
        ShipClassCatalog catalog = new(clock);

        Assert.Throws<ArgumentNullException>(() => catalog.Register(null!));
        Assert.Throws<ArgumentNullException>(() => catalog.RegisterAndPublish(null!));

        ShipClass cruiser = ShipClass.Create(ShipClassId.Create("z-cruiser"), "Cruiser", 200, 100, 4.0, 3.0, 50, 10).Value;
        ShipClass scout = ShipClass.Create(ShipClassId.Create("a-scout"), "Scout", 80, 40, 8.0, 1.5, 40, 6).Value;

        Assert.True(catalog.Register(cruiser).IsSuccess);
        Assert.Equal("ShipClassCatalog.DuplicateId", catalog.Register(cruiser).Error!.Code);

        // External Publish() on the draft must not mutate the catalog entry or bypass catalog events.
        ShipClass externalPublished = cruiser.Publish().Value;
        Assert.True(externalPublished.IsPublished);
        Assert.Empty(catalog.GetPublished());

        ShipClass prePublished = ShipClass.Create(ShipClassId.Create("pre"), "Pre", 50, 0, 2.0, 1.0, 10, 2).Value.Publish().Value;
        Assert.Equal("ShipClassCatalog.AlreadyPublished", catalog.Register(prePublished).Error!.Code);

        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal("ShipClassCatalog.NotFound", catalog.Publish(ShipClassId.Create("missing")).Error!.Code);
        DomainResult<ShipClass> publishedCruiser = catalog.Publish(cruiser.Id);
        Assert.True(publishedCruiser.IsSuccess);
        Assert.True(publishedCruiser.Value.IsPublished);
        Assert.Equal("ShipClass.AlreadyPublished", catalog.Publish(cruiser.Id).Error!.Code);

        clock.Advance(TimeSpan.FromMinutes(1));
        DomainResult<ShipClass> publishedScout = catalog.RegisterAndPublish(scout);
        Assert.True(publishedScout.IsSuccess);
        Assert.True(publishedScout.Value.IsPublished);

        ShipClass duplicateDraft = ShipClass.Create(scout.Id, "Duplicate Scout", 80, 40, 8.0, 1.5, 40, 6).Value;
        Assert.Equal("ShipClassCatalog.DuplicateId", catalog.RegisterAndPublish(duplicateDraft).Error!.Code);
        Assert.False(duplicateDraft.IsPublished);

        Assert.True(catalog.TryGet(scout.Id, out ShipClass? fetched));
        Assert.Same(publishedScout.Value, fetched);
        Assert.False(catalog.TryGet(ShipClassId.Create("none"), out _));

        clock.Advance(TimeSpan.FromMinutes(1));
        ShipClass draftOnly = ShipClass.Create(ShipClassId.Create("m-draft"), "Draft", 60, 20, 3.0, 1.5, 20, 4).Value;
        Assert.True(catalog.Register(draftOnly).IsSuccess);

        Assert.Equal([scout.Id, draftOnly.Id, cruiser.Id], catalog.GetAll().Select(static s => s.Id).ToArray());
        Assert.Equal([scout.Id, cruiser.Id], catalog.GetPublished().Select(static s => s.Id).ToArray());

        IReadOnlyList<IDomainEvent> snapshot = catalog.DomainEvents;
        Assert.Equal(5, snapshot.Count);

        ShipClassRegisteredEvent e0 = Assert.IsType<ShipClassRegisteredEvent>(snapshot[0]);
        ShipClassPublishedEvent e1 = Assert.IsType<ShipClassPublishedEvent>(snapshot[1]);
        ShipClassRegisteredEvent e2 = Assert.IsType<ShipClassRegisteredEvent>(snapshot[2]);
        ShipClassPublishedEvent e3 = Assert.IsType<ShipClassPublishedEvent>(snapshot[3]);
        ShipClassRegisteredEvent e4 = Assert.IsType<ShipClassRegisteredEvent>(snapshot[4]);

        Assert.Equal(cruiser.Id, e0.ShipClassId);
        Assert.Equal(BaseUtcTimestamp, e0.OccurredAtUtc);
        Assert.Equal(cruiser.Id, e1.ShipClassId);
        Assert.Equal(BaseUtcTimestamp.AddMinutes(1), e1.OccurredAtUtc);
        Assert.Equal(scout.Id, e2.ShipClassId);
        Assert.Equal(BaseUtcTimestamp.AddMinutes(2), e2.OccurredAtUtc);
        Assert.Equal(scout.Id, e3.ShipClassId);
        Assert.Equal(BaseUtcTimestamp.AddMinutes(2), e3.OccurredAtUtc);
        Assert.Equal(draftOnly.Id, e4.ShipClassId);
        Assert.Equal(BaseUtcTimestamp.AddMinutes(3), e4.OccurredAtUtc);

        catalog.ClearDomainEvents();
        Assert.Empty(catalog.DomainEvents);
        Assert.Equal(5, snapshot.Count);
    }

    [Fact]
    public void WeaponCatalog_ShouldRegisterPublishQueryAndEmitImmutableEventsDeterministically()
    {
        Assert.Throws<ArgumentNullException>(() => new WeaponCatalog(null!));

        FixedTimeProvider clock = new(BaseTimestamp);
        WeaponCatalog catalog = new(clock);

        Assert.Throws<ArgumentNullException>(() => catalog.Register(null!));
        Assert.Throws<ArgumentNullException>(() => catalog.RegisterAndPublish(null!));

        WeaponType torpedo = WeaponType.Create(WeaponTypeId.Create("z-torpedo"), "Torpedo", 50, 10.0, 2.0, 3).Value;
        WeaponType missile = WeaponType.Create(WeaponTypeId.Create("a-missile"), "Missile", 25, 16.0, 1.0, 1).Value;

        Assert.True(catalog.Register(torpedo).IsSuccess);
        Assert.Equal("WeaponCatalog.DuplicateId", catalog.Register(torpedo).Error!.Code);

        // External Publish() on the draft must not mutate the catalog entry or bypass catalog events.
        WeaponType externalPublished = torpedo.Publish().Value;
        Assert.True(externalPublished.IsPublished);
        Assert.Empty(catalog.GetPublished());

        WeaponType prePublished = WeaponType.Create(WeaponTypeId.Create("pre"), "Pre", 10, 5.0, 1.0, 0).Value.Publish().Value;
        Assert.Equal("WeaponCatalog.AlreadyPublished", catalog.Register(prePublished).Error!.Code);

        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal("WeaponCatalog.NotFound", catalog.Publish(WeaponTypeId.Create("missing")).Error!.Code);
        DomainResult<WeaponType> publishedTorpedo = catalog.Publish(torpedo.Id);
        Assert.True(publishedTorpedo.IsSuccess);
        Assert.True(publishedTorpedo.Value.IsPublished);
        Assert.Equal("WeaponType.AlreadyPublished", catalog.Publish(torpedo.Id).Error!.Code);

        clock.Advance(TimeSpan.FromMinutes(1));
        DomainResult<WeaponType> publishedMissile = catalog.RegisterAndPublish(missile);
        Assert.True(publishedMissile.IsSuccess);
        Assert.True(publishedMissile.Value.IsPublished);

        WeaponType duplicateDraft = WeaponType.Create(missile.Id, "Duplicate Missile", 25, 16.0, 1.0, 1).Value;
        Assert.Equal("WeaponCatalog.DuplicateId", catalog.RegisterAndPublish(duplicateDraft).Error!.Code);
        Assert.False(duplicateDraft.IsPublished);

        Assert.True(catalog.TryGet(missile.Id, out WeaponType? fetched));
        Assert.Same(publishedMissile.Value, fetched);
        Assert.False(catalog.TryGet(WeaponTypeId.Create("none"), out _));

        clock.Advance(TimeSpan.FromMinutes(1));
        WeaponType draftOnly = WeaponType.Create(WeaponTypeId.Create("m-draft"), "Draft", 15, 8.0, 1.0, 2).Value;
        Assert.True(catalog.Register(draftOnly).IsSuccess);

        Assert.Equal([missile.Id, draftOnly.Id, torpedo.Id], catalog.GetAll().Select(static w => w.Id).ToArray());
        Assert.Equal([missile.Id, torpedo.Id], catalog.GetPublished().Select(static w => w.Id).ToArray());

        IReadOnlyList<IDomainEvent> snapshot = catalog.DomainEvents;
        Assert.Equal(5, snapshot.Count);

        WeaponTypeRegisteredEvent e0 = Assert.IsType<WeaponTypeRegisteredEvent>(snapshot[0]);
        WeaponTypePublishedEvent e1 = Assert.IsType<WeaponTypePublishedEvent>(snapshot[1]);
        WeaponTypeRegisteredEvent e2 = Assert.IsType<WeaponTypeRegisteredEvent>(snapshot[2]);
        WeaponTypePublishedEvent e3 = Assert.IsType<WeaponTypePublishedEvent>(snapshot[3]);
        WeaponTypeRegisteredEvent e4 = Assert.IsType<WeaponTypeRegisteredEvent>(snapshot[4]);

        Assert.Equal(torpedo.Id, e0.WeaponTypeId);
        Assert.Equal(BaseUtcTimestamp, e0.OccurredAtUtc);
        Assert.Equal(torpedo.Id, e1.WeaponTypeId);
        Assert.Equal(BaseUtcTimestamp.AddMinutes(1), e1.OccurredAtUtc);
        Assert.Equal(missile.Id, e2.WeaponTypeId);
        Assert.Equal(BaseUtcTimestamp.AddMinutes(2), e2.OccurredAtUtc);
        Assert.Equal(missile.Id, e3.WeaponTypeId);
        Assert.Equal(BaseUtcTimestamp.AddMinutes(2), e3.OccurredAtUtc);
        Assert.Equal(draftOnly.Id, e4.WeaponTypeId);
        Assert.Equal(BaseUtcTimestamp.AddMinutes(3), e4.OccurredAtUtc);

        catalog.ClearDomainEvents();
        Assert.Empty(catalog.DomainEvents);
        Assert.Equal(5, snapshot.Count);
    }
}
