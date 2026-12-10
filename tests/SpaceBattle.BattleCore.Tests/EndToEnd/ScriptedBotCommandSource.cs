using SpaceBattle.BattleCore.Abstractions;

namespace SpaceBattle.BattleCore.Tests.EndToEnd;

/// <summary>
/// Deterministic scripted / Proxy bot command source (Context 1 test double, PRAC06 Proxy-agent pattern).
/// Records every <see cref="BotDecisionContext"/> observed across ticks for verification.
/// </summary>
internal sealed class ScriptedBotCommandSource : IBotCommandSource
{
    private readonly Dictionary<int, Func<BotDecisionContext, IReadOnlyList<IBattleCommand>>> _tickHandlers = [];
    private readonly Func<BotDecisionContext, IReadOnlyList<IBattleCommand>>? _defaultHandler;
    private readonly List<BotDecisionContext> _observedContexts = [];

    public ScriptedBotCommandSource(
        Func<BotDecisionContext, IReadOnlyList<IBattleCommand>>? defaultHandler = null)
    {
        _defaultHandler = defaultHandler;
    }

    public IReadOnlyList<BotDecisionContext> ObservedContexts => _observedContexts;

    public static ScriptedBotCommandSource Idle()
    {
        return new ScriptedBotCommandSource();
    }

    public ScriptedBotCommandSource OnTick(
        int tickNumber,
        params IBattleCommand[] commands)
    {
        IBattleCommand[] snapshot = [.. commands];
        _tickHandlers[tickNumber] = _ => snapshot;
        return this;
    }

    public ScriptedBotCommandSource OnTick(
        int tickNumber,
        Func<BotDecisionContext, IReadOnlyList<IBattleCommand>> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        _tickHandlers[tickNumber] = handler;
        return this;
    }

    public IReadOnlyList<IBattleCommand> GetCommands(BotDecisionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _observedContexts.Add(context);

        if (_tickHandlers.TryGetValue(context.TickNumber, out Func<BotDecisionContext, IReadOnlyList<IBattleCommand>>? handler))
        {
            return handler(context);
        }

        return _defaultHandler is not null
            ? _defaultHandler(context)
            : [];
    }
}
