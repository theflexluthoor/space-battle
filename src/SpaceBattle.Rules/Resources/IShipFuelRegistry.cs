using System.Diagnostics.CodeAnalysis;

using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.Rules.Resources;

/// <summary>
/// Registry port storing per-ship fuel tanks for resource interceptors and refueler coordination (Flows 4.1, 4.2, 4.6).
/// </summary>
public interface IShipFuelRegistry
{
    DomainResult Register(ShipFuelTank tank);

    bool TryGet(ShipId shipId, [NotNullWhen(true)] out ShipFuelTank? tank);

    IReadOnlyList<ShipFuelTank> GetAll();
}
