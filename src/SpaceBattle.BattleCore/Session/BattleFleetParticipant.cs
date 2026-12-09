using SpaceBattle.BattleCore.Abstractions;
using SpaceBattle.BattleCore.Entities;

namespace SpaceBattle.BattleCore.Session;

/// <summary>
/// Pairs a validated fleet composition with its bot command source (Context 1 &amp; 2 boundary binding).
/// </summary>
public sealed class BattleFleetParticipant
{
    public BattleFleetParticipant(FleetComposition composition, IBotCommandSource commandSource)
    {
        ArgumentNullException.ThrowIfNull(composition);
        ArgumentNullException.ThrowIfNull(commandSource);

        Composition = composition;
        CommandSource = commandSource;
    }

    public FleetComposition Composition { get; }

    public IBotCommandSource CommandSource { get; }
}
