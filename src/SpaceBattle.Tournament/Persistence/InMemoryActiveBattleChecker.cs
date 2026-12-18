using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.Tournament.Persistence;

/// <summary>
/// Thread-safe reference-counted in-memory adapter for <see cref="IActiveBattleChecker"/>.
/// Tracks concurrent active sessions per player so ending one match does not clear another ongoing match.
/// </summary>
public sealed class InMemoryActiveBattleChecker : IActiveBattleChecker
{
    private readonly Lock _lock = new();
    private readonly Dictionary<PlayerId, int> _activeBattleCounts = [];

    public bool HasActiveBattle(PlayerId playerId)
    {
        if (playerId.IsEmpty)
        {
            throw new ArgumentException("PlayerId cannot be empty.", nameof(playerId));
        }

        using (_lock.EnterScope())
        {
            return _activeBattleCounts.ContainsKey(playerId);
        }
    }

    public void MarkBattleStarted(PlayerId playerId)
    {
        if (playerId.IsEmpty)
        {
            throw new ArgumentException("PlayerId cannot be empty.", nameof(playerId));
        }

        using (_lock.EnterScope())
        {
            _activeBattleCounts[playerId] = _activeBattleCounts.TryGetValue(playerId, out int count)
                ? count + 1
                : 1;
        }
    }

    public void MarkBattleEnded(PlayerId playerId)
    {
        if (playerId.IsEmpty)
        {
            throw new ArgumentException("PlayerId cannot be empty.", nameof(playerId));
        }

        using (_lock.EnterScope())
        {
            if (!_activeBattleCounts.TryGetValue(playerId, out int count))
            {
                return;
            }

            if (count <= 1)
            {
                _ = _activeBattleCounts.Remove(playerId);
            }
            else
            {
                _activeBattleCounts[playerId] = count - 1;
            }
        }
    }
}
