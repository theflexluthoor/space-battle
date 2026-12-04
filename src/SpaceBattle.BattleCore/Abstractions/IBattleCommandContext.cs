using SpaceBattle.BattleCore.Catalogs;
using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Abstractions;

/// <summary>
/// Execution port invoked polymorphically by <see cref="IBattleCommand"/> implementations,
/// eliminating type-based switch/if dispatch (OCP).
/// </summary>
public interface IBattleCommandContext
{
    DomainResult MoveShip(ShipId shipId);

    DomainResult RotateShip(ShipId shipId, RotationDirection direction, int steps);

    DomainResult LaunchMissile(ShipId shipId, WeaponTypeId weaponTypeId);
}
