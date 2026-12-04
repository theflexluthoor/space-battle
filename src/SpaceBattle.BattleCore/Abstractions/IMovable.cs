using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Abstractions;

/// <summary>
/// Narrow behavioral contract for any battle entity capable of translational motion (ISP/LSP).
/// Intentionally decoupled from <see cref="IRotatable"/> because missiles move without rotating.
/// </summary>
public interface IMovable
{
    Vector2D Position { get; }

    Vector2D Velocity { get; }

    DomainResult Move();
}
