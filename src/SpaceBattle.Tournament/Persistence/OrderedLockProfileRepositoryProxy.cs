using System.Collections.Concurrent;

using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Tournament.Profiles;

namespace SpaceBattle.Tournament.Persistence;

/// <summary>
/// Deadlock-free Synchronization Proxy over <see cref="IPlayerProfileRepository"/>.
/// Always acquires per-player locks in strict canonical order <c>min(PlayerId) -&gt; max(PlayerId)</c>,
/// breaking Coffman's 4th condition (Circular Wait) and preventing AB-BA deadlocks during concurrent match completion.
/// </summary>
public sealed class OrderedLockProfileRepositoryProxy : IPlayerProfileRepository
{
    private readonly IPlayerProfileRepository _inner;
    private readonly ConcurrentDictionary<PlayerId, Lock> _playerLocks = new();
    private readonly Lock _storageLock = new();

    public OrderedLockProfileRepositoryProxy(IPlayerProfileRepository inner)
    {
        ArgumentNullException.ThrowIfNull(inner);
        _inner = inner;
    }

    public static (PlayerId LowerPlayerId, PlayerId UpperPlayerId) ResolveCanonicalLockOrder(
        PlayerId firstPlayerId,
        PlayerId secondPlayerId)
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

        return firstPlayerId < secondPlayerId
            ? (firstPlayerId, secondPlayerId)
            : (secondPlayerId, firstPlayerId);
    }

    public PlayerProfile? FindById(PlayerId playerId)
    {
        if (playerId.IsEmpty)
        {
            throw new ArgumentException("PlayerId cannot be empty.", nameof(playerId));
        }

        Lock playerLock = GetPlayerLock(playerId);
        using (playerLock.EnterScope())
        {
            return FindByIdUnderStorageLock(playerId);
        }
    }

    public void Save(PlayerProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        Lock playerLock = GetPlayerLock(profile.PlayerId);
        using (playerLock.EnterScope())
        {
            SaveUnderStorageLock(profile);
        }
    }

    public IReadOnlyList<PlayerProfile> GetAll()
    {
        using (_storageLock.EnterScope())
        {
            return _inner.GetAll();
        }
    }

    public TResult ExecuteAtomic<TResult>(PlayerId playerId, Func<IPlayerProfileRepository, TResult> operation)
    {
        if (playerId.IsEmpty)
        {
            throw new ArgumentException("PlayerId cannot be empty.", nameof(playerId));
        }

        ArgumentNullException.ThrowIfNull(operation);

        Lock playerLock = GetPlayerLock(playerId);
        using (playerLock.EnterScope())
        {
            ScopedLockedRepository scopedRepository = new(this, playerId, secondAllowedPlayerId: null);
            return operation(scopedRepository);
        }
    }

    public TResult ExecutePairAtomic<TResult>(
        PlayerId firstPlayerId,
        PlayerId secondPlayerId,
        Func<IPlayerProfileRepository, TResult> operation)
    {
        ArgumentNullException.ThrowIfNull(operation);

        (PlayerId lowerPlayerId, PlayerId upperPlayerId) = ResolveCanonicalLockOrder(firstPlayerId, secondPlayerId);
        Lock firstLock = GetPlayerLock(lowerPlayerId);
        Lock secondLock = GetPlayerLock(upperPlayerId);

        using (firstLock.EnterScope())
        using (secondLock.EnterScope())
        {
            ScopedLockedRepository scopedRepository = new(this, lowerPlayerId, upperPlayerId);
            return operation(scopedRepository);
        }
    }

    private Lock GetPlayerLock(PlayerId playerId)
    {
        return _playerLocks.GetOrAdd(playerId, static _ => new Lock());
    }

    private PlayerProfile? FindByIdUnderStorageLock(PlayerId playerId)
    {
        using (_storageLock.EnterScope())
        {
            return _inner.FindById(playerId);
        }
    }

    private void SaveUnderStorageLock(PlayerProfile profile)
    {
        using (_storageLock.EnterScope())
        {
            _inner.Save(profile);
        }
    }

    private sealed class ScopedLockedRepository : IPlayerProfileRepository
    {
        private readonly OrderedLockProfileRepositoryProxy _proxy;
        private readonly PlayerId _firstAllowedPlayerId;
        private readonly PlayerId? _secondAllowedPlayerId;

        internal ScopedLockedRepository(
            OrderedLockProfileRepositoryProxy proxy,
            PlayerId firstAllowedPlayerId,
            PlayerId? secondAllowedPlayerId)
        {
            _proxy = proxy;
            _firstAllowedPlayerId = firstAllowedPlayerId;
            _secondAllowedPlayerId = secondAllowedPlayerId;
        }

        public PlayerProfile? FindById(PlayerId playerId)
        {
            if (playerId.IsEmpty)
            {
                throw new ArgumentException("PlayerId cannot be empty.", nameof(playerId));
            }

            EnsurePlayerLocked(playerId);
            return _proxy.FindByIdUnderStorageLock(playerId);
        }

        public void Save(PlayerProfile profile)
        {
            ArgumentNullException.ThrowIfNull(profile);
            EnsurePlayerLocked(profile.PlayerId);
            _proxy.SaveUnderStorageLock(profile);
        }

        public IReadOnlyList<PlayerProfile> GetAll()
        {
            return _proxy.GetAll();
        }

        public TResult ExecuteAtomic<TResult>(PlayerId playerId, Func<IPlayerProfileRepository, TResult> operation)
        {
            throw new InvalidOperationException(
                "Nested atomic lock acquisition is forbidden to preserve deadlock-free lock ordering.");
        }

        public TResult ExecutePairAtomic<TResult>(
            PlayerId firstPlayerId,
            PlayerId secondPlayerId,
            Func<IPlayerProfileRepository, TResult> operation)
        {
            throw new InvalidOperationException(
                "Nested atomic lock acquisition is forbidden to preserve deadlock-free lock ordering.");
        }

        private void EnsurePlayerLocked(PlayerId playerId)
        {
            bool isAllowed = playerId == _firstAllowedPlayerId
                || (_secondAllowedPlayerId is { } secondId && playerId == secondId);

            if (!isAllowed)
            {
                throw new InvalidOperationException(
                    $"Player '{playerId}' is not locked in the current atomic repository scope.");
            }
        }
    }
}
