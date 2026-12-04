using SpaceBattle.BattleCore.Catalogs;
using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.BattleCore.Entities;

/// <summary>
/// Step-by-step builder interface for fleet composition and arena placement (Flow 3.10).
/// Intentionally omits Build/GetResult to preserve Builder polymorphism and composability (LSP).
/// </summary>
public interface IFleetCompositionBuilder
{
    IFleetCompositionBuilder ForFleet(FleetId fleetId, PlayerId playerId);

    IFleetCompositionBuilder WithinBounds(SectorBounds bounds);

    IFleetCompositionBuilder AddShip(ShipId shipId, ShipClass shipClass, Vector2D position, DiscreteAngle heading);
}
