using SpaceBattle.BattleCore.Entities;
using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Policies;

/// <summary>
/// Domain policy strategy controlling periodic sensor recalculation and line-of-sight filtering (Flow 3.12).
/// </summary>
public interface ISensorVisibilityPolicy
{
    SensorProfile Profile { get; }

    IReadOnlyList<IDomainEvent> DomainEvents { get; }

    DomainResult Configure(SensorProfile profile);

    bool ShouldRecalculate(int tickNumber);

    DomainResult<FleetVisibilitySnapshot> ComputeVisibility(
        FleetAggregate observerFleet,
        IReadOnlyList<FleetAggregate> allFleets,
        IReadOnlyList<MissileEntity> activeMissiles,
        int tickNumber);

    void ClearDomainEvents();
}
