using SpaceBattle.BattleCore.Catalogs;
using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.BattleCore.Entities;

/// <summary>
/// Composite Builder forwarding every configuration step to an ordered group of <see cref="IFleetCompositionBuilder"/>
/// instances without requiring a <c>Build()</c> method on the interface (LSP + Composite Builder, PRAC05, LEC07).
/// </summary>
public sealed class MacroFleetCompositionBuilder : IFleetCompositionBuilder
{
    private readonly IFleetCompositionBuilder[] _builders;

    public MacroFleetCompositionBuilder(IEnumerable<IFleetCompositionBuilder> builders)
    {
        ArgumentNullException.ThrowIfNull(builders);

        IFleetCompositionBuilder[] materialized = builders.ToArray();
        if (materialized.Length == 0)
        {
            throw new ArgumentException("MacroFleetCompositionBuilder requires at least one inner builder.", nameof(builders));
        }

        for (int index = 0; index < materialized.Length; index++)
        {
            if (materialized[index] is null)
            {
                throw new ArgumentException("Inner builders collection cannot contain null elements.", nameof(builders));
            }
        }

        _builders = materialized;
    }

    public int BuilderCount => _builders.Length;

    public IFleetCompositionBuilder ForFleet(FleetId fleetId, PlayerId playerId)
    {
        for (int index = 0; index < _builders.Length; index++)
        {
            _ = _builders[index].ForFleet(fleetId, playerId);
        }

        return this;
    }

    public IFleetCompositionBuilder WithinBounds(SectorBounds bounds)
    {
        for (int index = 0; index < _builders.Length; index++)
        {
            _ = _builders[index].WithinBounds(bounds);
        }

        return this;
    }

    public IFleetCompositionBuilder AddShip(
        ShipId shipId,
        ShipClass shipClass,
        Vector2D position,
        DiscreteAngle heading)
    {
        for (int index = 0; index < _builders.Length; index++)
        {
            _ = _builders[index].AddShip(shipId, shipClass, position, heading);
        }

        return this;
    }
}
