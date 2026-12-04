using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Catalogs;

/// <summary>
/// Specification aggregate defining validated technical characteristics of a ship class (Flow 3.7).
/// </summary>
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
        int baseAmmoCapacity)
    {
        Id = id;
        Name = name;
        MaxHull = maxHull;
        MaxShield = maxShield;
        Speed = speed;
        HitboxRadius = hitboxRadius;
        BaseFuelCapacity = baseFuelCapacity;
        BaseAmmoCapacity = baseAmmoCapacity;
        Status = PublicationStatus.Draft;
    }

    public ShipClassId Id { get; }

    public string Name { get; }

    public int MaxHull { get; }

    public int MaxShield { get; }

    public double Speed { get; }

    public double HitboxRadius { get; }

    public int BaseFuelCapacity { get; }

    public int BaseAmmoCapacity { get; }

    public PublicationStatus Status { get; private set; }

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
            baseAmmoCapacity));
    }

    public DomainResult Publish()
    {
        if (IsPublished)
        {
            return DomainResult.Failure("ShipClass.AlreadyPublished", $"Ship class '{Id}' is already published.");
        }

        Status = PublicationStatus.Published;
        return DomainResult.Success();
    }
}
