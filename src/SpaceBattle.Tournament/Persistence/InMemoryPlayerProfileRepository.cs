using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Tournament.Profiles;

namespace SpaceBattle.Tournament.Persistence;

/// <summary>
/// Single-threaded in-memory repository for <see cref="PlayerProfile"/> aggregates (RealSubject, SRP).
/// Concurrency synchronization is delegated to <see cref="OrderedLockProfileRepositoryProxy"/>.
/// </summary>
public sealed class InMemoryPlayerProfileRepository : IPlayerProfileRepository
{
    private readonly Dictionary<PlayerId, PlayerProfile> _profiles = [];

    public PlayerProfile? FindById(PlayerId playerId)
    {
        if (playerId.IsEmpty)
        {
            throw new ArgumentException("PlayerId cannot be empty.", nameof(playerId));
        }

        return _profiles.GetValueOrDefault(playerId);
    }

    public void Save(PlayerProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        _profiles[profile.PlayerId] = profile;
    }

    public IReadOnlyList<PlayerProfile> GetAll()
    {
        PlayerProfile[] ordered = _profiles.Values
            .OrderBy(static profile => profile.PlayerId)
            .ToArray();
        return Array.AsReadOnly(ordered);
    }

    public TResult ExecuteAtomic<TResult>(PlayerId playerId, Func<IPlayerProfileRepository, TResult> operation)
    {
        if (playerId.IsEmpty)
        {
            throw new ArgumentException("PlayerId cannot be empty.", nameof(playerId));
        }

        ArgumentNullException.ThrowIfNull(operation);
        return operation(this);
    }

    public TResult ExecutePairAtomic<TResult>(
        PlayerId firstPlayerId,
        PlayerId secondPlayerId,
        Func<IPlayerProfileRepository, TResult> operation)
    {
        if (firstPlayerId.IsEmpty)
        {
            throw new ArgumentException("FirstPlayerId cannot be empty.", nameof(firstPlayerId));
        }

        if (secondPlayerId.IsEmpty)
        {
            throw new ArgumentException("SecondPlayerId cannot be empty.", nameof(secondPlayerId));
        }

        if (firstPlayerId == secondPlayerId)
        {
            throw new ArgumentException("Participants must be two distinct players.", nameof(secondPlayerId));
        }

        ArgumentNullException.ThrowIfNull(operation);
        return operation(this);
    }
}
