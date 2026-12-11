using System.Diagnostics.CodeAnalysis;

using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.Rules.Resources;

/// <summary>
/// Registry port storing per-ship missile ammo bays for ammo interception and telemetry summaries (Flow 4.3).
/// </summary>
public interface IShipAmmoRegistry
{
    DomainResult Register(ShipAmmoBay ammoBay);

    bool TryGet(ShipId shipId, [NotNullWhen(true)] out ShipAmmoBay? ammoBay);

    IReadOnlyList<ShipAmmoBay> GetAll();
}
