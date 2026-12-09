using SpaceBattle.BattleCore.Physics;
using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.BattleCore.Extensions;

/// <summary>
/// Continuous tick trajectory of an active missile for CCD reuse by external environment plugins (Flow 4.5, HS-7).
/// </summary>
public sealed record MissileTickTrajectory(
    MissileId MissileId,
    FleetId OwnerFleetId,
    SweptCircle Sweep);
