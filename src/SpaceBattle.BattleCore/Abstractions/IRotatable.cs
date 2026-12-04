using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Abstractions;

/// <summary>
/// Narrow behavioral contract for entities capable of discrete heading rotation (ISP/LSP).
/// </summary>
public interface IRotatable
{
    DiscreteAngle Heading { get; }

    DomainResult Rotate(RotationDirection direction, int steps = 1);
}
