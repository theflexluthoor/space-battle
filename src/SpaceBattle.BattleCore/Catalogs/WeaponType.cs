using System.Text.Json.Serialization;

using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Catalogs;

/// <summary>
/// Immutable specification defining validated technical characteristics of a weapon type (Flow 3.8).
/// </summary>
[JsonConverter(typeof(WeaponTypeJsonConverter))]
public sealed class WeaponType
{
    private WeaponType(
        WeaponTypeId id,
        string name,
        int damage,
        double missileSpeed,
        double blastRadius,
        int cooldownTicks,
        PublicationStatus status)
    {
        Id = id;
        Name = name;
        Damage = damage;
        MissileSpeed = missileSpeed;
        BlastRadius = blastRadius;
        CooldownTicks = cooldownTicks;
        Status = status;
    }

    public WeaponTypeId Id { get; }

    public string Name { get; }

    public int Damage { get; }

    public double MissileSpeed { get; }

    public double BlastRadius { get; }

    public int CooldownTicks { get; }

    public PublicationStatus Status { get; }

    [JsonIgnore]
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
            cooldownTicks,
            PublicationStatus.Draft));
    }

    public DomainResult<WeaponType> Publish()
    {
        if (IsPublished)
        {
            return DomainResult.Failure<WeaponType>("WeaponType.AlreadyPublished", $"Weapon type '{Id}' is already published.");
        }

        return DomainResult.Success(new WeaponType(
            Id,
            Name,
            Damage,
            MissileSpeed,
            BlastRadius,
            CooldownTicks,
            PublicationStatus.Published));
    }

    internal static DomainResult<WeaponType> Restore(
        WeaponTypeId id,
        string name,
        int damage,
        double missileSpeed,
        double blastRadius,
        int cooldownTicks,
        PublicationStatus status)
    {
        if (!Enum.IsDefined(status))
        {
            return DomainResult.Failure<WeaponType>(
                "WeaponType.InvalidStatus",
                "PublicationStatus must be Draft or Published.");
        }

        DomainResult<WeaponType> draft = Create(
            id,
            name,
            damage,
            missileSpeed,
            blastRadius,
            cooldownTicks);

        if (draft.IsFailure)
        {
            return draft;
        }

        return status == PublicationStatus.Published ? draft.Value.Publish() : draft;
    }
}
