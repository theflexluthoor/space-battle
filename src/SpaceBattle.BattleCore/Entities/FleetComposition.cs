using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Entities;

/// <summary>
/// Validated immutable fleet composition ready for arena deployment (Flow 3.10).
/// </summary>
public sealed class FleetComposition
{
    internal FleetComposition(
        FleetId fleetId,
        PlayerId playerId,
        SectorBounds sectorBounds,
        ShipPlacement[] orderedPlacements)
    {
        FleetId = fleetId;
        PlayerId = playerId;
        SectorBounds = sectorBounds;
        Placements = Array.AsReadOnly(orderedPlacements);
    }

    public FleetId FleetId { get; }

    public PlayerId PlayerId { get; }

    public SectorBounds SectorBounds { get; }

    public IReadOnlyList<ShipPlacement> Placements { get; }

    public FleetAggregate CreateFleet(TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);

        SpaceShip[] ships = new SpaceShip[Placements.Count];
        for (int i = 0; i < Placements.Count; i++)
        {
            ShipPlacement placement = Placements[i];
            ships[i] = SpaceShip.Create(
                placement.ShipId,
                FleetId,
                placement.ShipClass,
                placement.Position,
                placement.Heading,
                timeProvider).Value;
        }

        return FleetAggregate.Create(FleetId, PlayerId, ships, timeProvider).Value;
    }

    public static DomainResult ValidateArenaReadiness(FleetComposition first, FleetComposition second)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);

        if (first.SectorBounds != second.SectorBounds)
        {
            return DomainResult.Failure(
                "FleetComposition.MismatchedBounds",
                "Both fleets must be deployed within identical sector bounds.");
        }

        if (first.FleetId == second.FleetId)
        {
            return DomainResult.Failure(
                "FleetComposition.DuplicateFleetId",
                "Participating fleets must have distinct identifiers.");
        }

        if (first.PlayerId == second.PlayerId)
        {
            return DomainResult.Failure(
                "FleetComposition.DuplicatePlayerId",
                "Participating fleets must belong to distinct players.");
        }

        HashSet<ShipId> firstShipIds = first.Placements
            .Select(static p => p.ShipId)
            .ToHashSet();

        foreach (ShipPlacement secondPlacement in second.Placements)
        {
            if (firstShipIds.Contains(secondPlacement.ShipId))
            {
                return DomainResult.Failure(
                    "FleetComposition.DuplicateShipIdAcrossFleets",
                    $"Ship '{secondPlacement.ShipId}' appears in both fleets.");
            }
        }

        foreach (ShipPlacement firstPlacement in first.Placements)
        {
            foreach (ShipPlacement secondPlacement in second.Placements)
            {
                if (AreHitboxesOverlapping(firstPlacement, secondPlacement))
                {
                    return DomainResult.Failure(
                        "FleetComposition.OverlappingShipsAcrossFleets",
                        $"Ships '{firstPlacement.ShipId}' and '{secondPlacement.ShipId}' overlap on the arena.");
                }
            }
        }

        return DomainResult.Success();
    }

    internal static bool AreHitboxesOverlapping(ShipPlacement first, ShipPlacement second)
    {
        double distance = double.Hypot(
            first.Position.X - second.Position.X,
            first.Position.Y - second.Position.Y);
        double minSeparation = first.ShipClass.HitboxRadius + second.ShipClass.HitboxRadius;
        return distance < minSeparation;
    }
}
