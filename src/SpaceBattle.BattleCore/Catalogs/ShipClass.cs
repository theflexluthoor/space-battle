using System.Text.Json.Serialization;

using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Catalogs;

/// <summary>
/// Immutable specification defining validated technical characteristics of a ship class (Flow 3.7).
/// </summary>
[JsonConverter(typeof(ShipClassJsonConverter))]
public sealed class ShipClass
{
    private ShipClass(
        ShipClassId id,
        string name,
        int maxHull,
        int maxShield,
        double speed,
        double hitboxRadius,
        int baseFuelCapacity,
        int baseAmmoCapacity,
        PublicationStatus status)
    {
        Id = id;
        Name = name;
        MaxHull = maxHull;
        MaxShield = maxShield;
        Speed = speed;
        HitboxRadius = hitboxRadius;
        BaseFuelCapacity = baseFuelCapacity;
        BaseAmmoCapacity = baseAmmoCapacity;
        Status = status;
    }

    public ShipClassId Id { get; }

    public string Name { get; }

    public int MaxHull { get; }

    public int MaxShield { get; }

    public double Speed { get; }

    public double HitboxRadius { get; }

    public int BaseFuelCapacity { get; }

    public int BaseAmmoCapacity { get; }

    public PublicationStatus Status { get; }

    [JsonIgnore]
    public bool IsPublished => Status == PublicationStatus.Published;

    public static DomainResult<ShipClass> Create(
        ShipClassId id,
        string name,
        int maxHull,
        int maxShield,
        double speed,
        double hitboxRadius,
        int baseFuelCapacity,
        int baseAmmoCapacity)
    {
        if (id.IsEmpty)
        {
            return DomainResult.Failure<ShipClass>("ShipClass.EmptyId", "Ship class identifier cannot be empty.");
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            return DomainResult.Failure<ShipClass>("ShipClass.EmptyName", "Ship class name cannot be empty.");
        }

        if (maxHull <= 0)
        {
            return DomainResult.Failure<ShipClass>("ShipClass.InvalidHull", "MaxHull must be strictly positive.");
        }

        if (maxShield < 0)
        {
            return DomainResult.Failure<ShipClass>("ShipClass.InvalidShield", "MaxShield cannot be negative.");
        }

        if (!double.IsFinite(speed) || speed <= 0.0)
        {
            return DomainResult.Failure<ShipClass>("ShipClass.InvalidSpeed", "Speed must be a finite positive number.");
        }

        if (!double.IsFinite(hitboxRadius) || hitboxRadius <= 0.0)
        {
            return DomainResult.Failure<ShipClass>(
                "ShipClass.InvalidHitboxRadius",
                "HitboxRadius must be a finite positive number.");
        }

        if (baseFuelCapacity < 0)
        {
            return DomainResult.Failure<ShipClass>(
                "ShipClass.InvalidFuelCapacity",
                "BaseFuelCapacity cannot be negative.");
        }

        if (baseAmmoCapacity < 0)
        {
            return DomainResult.Failure<ShipClass>(
                "ShipClass.InvalidAmmoCapacity",
                "BaseAmmoCapacity cannot be negative.");
        }

        return DomainResult.Success(new ShipClass(
            id,
            name.Trim(),
            maxHull,
            maxShield,
            speed,
            hitboxRadius,
            baseFuelCapacity,
            baseAmmoCapacity,
            PublicationStatus.Draft));
    }

    public DomainResult<ShipClass> Publish()
    {
        if (IsPublished)
        {
            return DomainResult.Failure<ShipClass>("ShipClass.AlreadyPublished", $"Ship class '{Id}' is already published.");
        }

        return DomainResult.Success(new ShipClass(
            Id,
            Name,
            MaxHull,
            MaxShield,
            Speed,
            HitboxRadius,
            BaseFuelCapacity,
            BaseAmmoCapacity,
            PublicationStatus.Published));
    }

    internal static DomainResult<ShipClass> Restore(
        ShipClassId id,
        string name,
        int maxHull,
        int maxShield,
        double speed,
        double hitboxRadius,
        int baseFuelCapacity,
        int baseAmmoCapacity,
        PublicationStatus status)
    {
        if (!Enum.IsDefined(status))
        {
            return DomainResult.Failure<ShipClass>(
                "ShipClass.InvalidStatus",
                "PublicationStatus must be Draft or Published.");
        }

        DomainResult<ShipClass> draft = Create(
            id,
            name,
            maxHull,
            maxShield,
            speed,
            hitboxRadius,
            baseFuelCapacity,
            baseAmmoCapacity);

        if (draft.IsFailure)
        {
            return draft;
        }

        return status == PublicationStatus.Published ? draft.Value.Publish() : draft;
    }
}
