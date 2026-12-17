using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Tournament.Profiles;

namespace SpaceBattle.Tournament.Persistence;

/// <summary>
/// Port for persisting and atomically updating <see cref="PlayerProfile"/> aggregates.
/// </summary>
public interface IPlayerProfileRepository
{
    PlayerProfile? FindById(PlayerId playerId);

    void Save(PlayerProfile profile);

    IReadOnlyList<PlayerProfile> GetAll();

    TResult ExecuteAtomic<TResult>(PlayerId playerId, Func<IPlayerProfileRepository, TResult> operation);

    TResult ExecutePairAtomic<TResult>(
        PlayerId firstPlayerId,
        PlayerId secondPlayerId,
        Func<IPlayerProfileRepository, TResult> operation);
}
