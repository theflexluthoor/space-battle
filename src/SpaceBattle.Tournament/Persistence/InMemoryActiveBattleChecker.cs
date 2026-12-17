using System.Collections.Concurrent;

using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.Tournament.Persistence;

/// <summary>
/// Thread-safe in-memory adapter for <see cref="IActiveBattleChecker"/>.
/// </summary>
public sealed class InMemoryActiveBattleChecker : IActiveBattleChecker
{
    private readonly ConcurrentDictionary<PlayerId, byte> _activePlayers = new();

    public bool HasActiveBattle(PlayerId playerId)
    {
        if (playerId.IsEmpty)
        {
            throw new ArgumentException("PlayerId cannot be empty.", nameof(playerId));
        }

        return _activePlayers.ContainsKey(playerId);
    }

    public void MarkBattleStarted(PlayerId playerId)
    {
        if (playerId.IsEmpty)
        {
            throw new ArgumentException("PlayerId cannot be empty.", nameof(playerId));
        }

        _activePlayers[playerId] = 0;
    }

    public void MarkBattleEnded(PlayerId playerId)
    {
        if (playerId.IsEmpty)
        {
            throw new ArgumentException("PlayerId cannot be empty.", nameof(playerId));
        }

        _activePlayers.TryRemove(playerId, out _);
    }
}
