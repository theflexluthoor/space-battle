using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Catalogs;

/// <summary>
/// Specification entity defining validated technical characteristics of a weapon type (Flow 3.8).
/// </summary>
public sealed class WeaponType
{
    private WeaponType(
        WeaponTypeId id,
        string name,
        int damage,
        double missileSpeed,
        double blastRadius,
        int cooldownTicks)
    {
        Id = id;
        Name = name;
        Damage = damage;
        MissileSpeed = missileSpeed;
        BlastRadius = blastRadius;
        CooldownTicks = cooldownTicks;
        Status = PublicationStatus.Draft;
    }

    public WeaponTypeId Id { get; }

    public string Name { get; }

    public int Damage { get; }

    public double MissileSpeed { get; }

    public double BlastRadius { get; }

    public int CooldownTicks { get; }

    public PublicationStatus Status { get; private set; }

    public bool IsPublished => Status == PublicationStatus.Published;

    public static DomainResult<WeaponType> Create(
        WeaponTypeId id,
        string name,
        int damage,
        double missileSpeed,
        double blastRadius,
        int cooldownTicks)
    {
        if (id.IsEmpty)
        {
            return DomainResult.Failure<WeaponType>("WeaponType.EmptyId", "Weapon type identifier cannot be empty.");
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            return DomainResult.Failure<WeaponType>("WeaponType.EmptyName", "Weapon type name cannot be empty.");
        }

        if (damage <= 0)
        {
            return DomainResult.Failure<WeaponType>("WeaponType.InvalidDamage", "Damage must be strictly positive.");
        }

        if (!double.IsFinite(missileSpeed) || missileSpeed <= 0.0)
        {
            return DomainResult.Failure<WeaponType>(
                "WeaponType.InvalidMissileSpeed",
                "MissileSpeed must be a finite positive number.");
        }

        if (!double.IsFinite(blastRadius) || blastRadius <= 0.0)
        {
            return DomainResult.Failure<WeaponType>(
                "WeaponType.InvalidBlastRadius",
                "BlastRadius must be a finite positive number.");
        }

        if (cooldownTicks < 0)
        {
            return DomainResult.Failure<WeaponType>(
                "WeaponType.InvalidCooldown",
                "CooldownTicks cannot be negative.");
        }

        return DomainResult.Success(new WeaponType(
            id,
            name.Trim(),
            damage,
            missileSpeed,
            blastRadius,
            cooldownTicks));
    }

    public DomainResult Publish()
    {
        if (IsPublished)
        {
            return DomainResult.Failure("WeaponType.AlreadyPublished", $"Weapon type '{Id}' is already published.");
        }

        Status = PublicationStatus.Published;
        return DomainResult.Success();
    }
}
