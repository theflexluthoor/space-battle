using SpaceBattle.BattleCore.Catalogs;
using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.BattleCore.Entities;

/// <summary>
/// Immutable ship placement descriptor inside a validated <see cref="FleetComposition"/>.
/// </summary>
public sealed record ShipPlacement(
    ShipId ShipId,
    ShipClass ShipClass,
    Vector2D Position,
    DiscreteAngle Heading);
