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

    private LaunchMissileCommand(ShipId shipId, WeaponTypeId weaponTypeId)
    {
        ShipId = shipId;
        WeaponTypeId = weaponTypeId;
    }

    public ShipId ShipId { get; }

    public WeaponTypeId WeaponTypeId { get; }

    public string CommandType => CanonicalType;

    public static DomainResult<LaunchMissileCommand> Create(ShipId shipId, WeaponTypeId weaponTypeId)
    {
        if (shipId.IsEmpty)
        {
            return DomainResult.Failure<LaunchMissileCommand>("Command.EmptyShipId", "ShipId cannot be empty.");
        }

        if (weaponTypeId.IsEmpty)
        {
            return DomainResult.Failure<LaunchMissileCommand>(
                "Command.EmptyWeaponTypeId",
                "WeaponTypeId cannot be empty.");
        }

        return DomainResult.Success(new LaunchMissileCommand(shipId, weaponTypeId));
    }

    public DomainResult Execute(IBattleCommandContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.LaunchMissile(ShipId, WeaponTypeId);
    }
}
