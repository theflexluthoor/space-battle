using SpaceBattle.BattleCore.Catalogs;
using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Entities;

/// <summary>
/// Validating builder that assembles a <see cref="FleetComposition"/> while enforcing all Flow 3.10 readiness invariants.
/// </summary>
public sealed class FleetCompositionBuilder : IFleetCompositionBuilder
{
    private readonly List<ShipPlacement> _placements = [];
    private FleetId _fleetId;
    private PlayerId _playerId;
    private SectorBounds _sectorBounds;

    public IFleetCompositionBuilder ForFleet(FleetId fleetId, PlayerId playerId)
    {
        _fleetId = fleetId;
        _playerId = playerId;
        return this;
    }

    public IFleetCompositionBuilder WithinBounds(SectorBounds bounds)
    {
        _sectorBounds = bounds;
        return this;
    }

    public IFleetCompositionBuilder AddShip(
        ShipId shipId,
        ShipClass shipClass,
        Vector2D position,
        DiscreteAngle heading)
    {
        _placements.Add(new ShipPlacement(shipId, shipClass, position, heading));
        return this;
    }

    public DomainResult<FleetComposition> Build()
    {
        if (_fleetId.IsEmpty)
        {
            return DomainResult.Failure<FleetComposition>(
                "FleetComposition.EmptyFleetId",
                "FleetId must be configured before building a fleet composition.");
        }

        if (_playerId.IsEmpty)
        {
            return DomainResult.Failure<FleetComposition>(
                "FleetComposition.EmptyPlayerId",
                "PlayerId must be configured before building a fleet composition.");
        }

        if (!_sectorBounds.IsInitialized)
        {
            return DomainResult.Failure<FleetComposition>(
                "FleetComposition.InvalidBounds",
                "Initialized SectorBounds must be configured before building a fleet composition.");
        }

        if (_placements.Count == 0)
        {
            return DomainResult.Failure<FleetComposition>(
                "FleetComposition.EmptyFleet",
                "Fleet composition must contain at least one ship.");
        }

        HashSet<ShipId> seenShipIds = [];
        for (int i = 0; i < _placements.Count; i++)
        {
            ShipPlacement current = _placements[i];

            if (current.ShipId.IsEmpty)
            {
                return DomainResult.Failure<FleetComposition>(
                    "FleetComposition.EmptyShipId",
                    "Every ship in a fleet composition must have a non-empty ShipId.");
            }

            if (!seenShipIds.Add(current.ShipId))
            {
                return DomainResult.Failure<FleetComposition>(
                    "FleetComposition.DuplicateShipId",
                    $"Duplicate ShipId '{current.ShipId}' detected in fleet composition.");
            }

            if (current.ShipClass is null || !current.ShipClass.IsPublished)
            {
                return DomainResult.Failure<FleetComposition>(
                    "FleetComposition.UnpublishedShipClass",
                    $"Ship '{current.ShipId}' references a missing or unpublished ship class.");
            }

            if (!current.Heading.IsInitialized)
            {
                return DomainResult.Failure<FleetComposition>(
                    "FleetComposition.InvalidHeading",
                    $"Ship '{current.ShipId}' must have an initialized discrete heading.");
            }

            if (!_sectorBounds.ContainsCircle(current.Position, current.ShipClass.HitboxRadius))
            {
                return DomainResult.Failure<FleetComposition>(
                    "FleetComposition.OutOfBounds",
                    $"Ship '{current.ShipId}' lies outside the configured sector bounds.");
            }

            for (int j = 0; j < i; j++)
            {
                ShipPlacement previous = _placements[j];
                double minSeparation = current.ShipClass.HitboxRadius + previous.ShipClass.HitboxRadius;
                double distanceSquared = current.Position.DistanceSquaredTo(previous.Position);

                if (distanceSquared < minSeparation * minSeparation)
                {
                    return DomainResult.Failure<FleetComposition>(
                        "FleetComposition.OverlappingShips",
                        $"Ships '{previous.ShipId}' and '{current.ShipId}' have overlapping hitboxes.");
                }
            }
        }

        ShipPlacement[] ordered = _placements
            .OrderBy(static placement => placement.ShipId)
            .ToArray();

        return DomainResult.Success(new FleetComposition(_fleetId, _playerId, _sectorBounds, ordered));
    }
}
