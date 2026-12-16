using System.Text.Json.Serialization;
using SpaceBattle.BattleCore.Abstractions;
using SpaceBattle.BattleCore.Catalogs;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Commands;

/// <summary>
/// Command instructing a ship to launch a missile of a specified weapon type (Flow 3.4).
/// </summary>
public sealed record LaunchMissileCommand : IBattleCommand
{
    public const string CanonicalType = "Battle.LaunchMissile";

    [JsonConstructor]
    public LaunchMissileCommand(ShipId shipId, WeaponTypeId weaponTypeId)
    {
        DomainError? error = Validate(shipId, weaponTypeId);
        if (error is not null)
        {
            throw new ArgumentException(error.Message);
        }

        ShipId = shipId;
        WeaponTypeId = weaponTypeId;
    }

    private LaunchMissileCommand(ShipId shipId, WeaponTypeId weaponTypeId, bool validated)
    {
        _ = validated;
        ShipId = shipId;
        WeaponTypeId = weaponTypeId;
    }

    public ShipId ShipId { get; }

    public WeaponTypeId WeaponTypeId { get; }

    [JsonIgnore]
    public string CommandType => CanonicalType;

    public static DomainResult<LaunchMissileCommand> Create(ShipId shipId, WeaponTypeId weaponTypeId)
    {
        DomainError? error = Validate(shipId, weaponTypeId);
        if (error is not null)
        {
            return DomainResult.Failure<LaunchMissileCommand>(error);
        }

        return DomainResult.Success(new LaunchMissileCommand(shipId, weaponTypeId, validated: true));
    }

    public DomainResult Execute(IBattleCommandContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.LaunchMissile(ShipId, WeaponTypeId);
    }

    private static DomainError? Validate(ShipId shipId, WeaponTypeId weaponTypeId)
    {
        if (shipId.IsEmpty)
        {
            return new DomainError("Command.EmptyShipId", "ShipId cannot be empty.");
        }

        if (weaponTypeId.IsEmpty)
        {
            return new DomainError("Command.EmptyWeaponTypeId", "WeaponTypeId cannot be empty.");
        }

        return null;
    }
}
