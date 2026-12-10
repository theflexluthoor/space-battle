using SpaceBattle.BattleCore.Extensions;
using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.Rules.Bus;

/// <summary>
/// Contract for a pluggable rule modifier registered inside <see cref="RuleBus"/> (Flow 4.7, HS-9).
/// Supports ISP by making action interception and tick phase hooks independently optional.
/// </summary>
public interface IRulePlugin
{
    RuleId Id { get; }

    int Priority { get; }

    IBattleActionInterceptor? ActionInterceptor { get; }

    ITickPhaseHook? TickPhaseHook { get; }
}
