using System.Text.Json.Serialization;

using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Session;

/// <summary>
/// Immutable validated configuration used to initialize a battle session (Context 2 boundary DTO, Flow 3.1).
/// </summary>
[JsonConverter(typeof(BattleSessionConfigJsonConverter))]
public sealed record BattleSessionConfig
{
    private BattleSessionConfig(
        SessionId sessionId,
        SeasonId seasonId,
        SectorBounds sectorBounds,
        int maxTicks,
        int seed,
        bool isRated)
    {
        SessionId = sessionId;
        SeasonId = seasonId;
        SectorBounds = sectorBounds;
        MaxTicks = maxTicks;
        Seed = seed;
        IsRated = isRated;
    }

    public SessionId SessionId { get; }

    public SeasonId SeasonId { get; }

    public SectorBounds SectorBounds { get; }

    public int MaxTicks { get; }

    public int Seed { get; }

    public bool IsRated { get; }

    public static DomainResult<BattleSessionConfig> Create(
        SessionId sessionId,
        SeasonId seasonId,
        SectorBounds sectorBounds,
        int maxTicks,
        int seed,
        bool isRated = true)
    {
        if (sessionId.IsEmpty)
        {
            return DomainResult.Failure<BattleSessionConfig>(
                "BattleSessionConfig.EmptySessionId",
                "SessionId cannot be empty.");
        }

        if (seasonId.IsEmpty)
        {
            return DomainResult.Failure<BattleSessionConfig>(
                "BattleSessionConfig.EmptySeasonId",
                "SeasonId cannot be empty.");
        }

        if (!sectorBounds.IsInitialized)
        {
            return DomainResult.Failure<BattleSessionConfig>(
                "BattleSessionConfig.InvalidSectorBounds",
                "SectorBounds must be initialized.");
        }

        if (maxTicks <= 0)
        {
            return DomainResult.Failure<BattleSessionConfig>(
                "BattleSessionConfig.InvalidMaxTicks",
                "MaxTicks must be strictly positive.");
        }

        return DomainResult.Success(new BattleSessionConfig(
            sessionId,
            seasonId,
            sectorBounds,
            maxTicks,
            seed,
            isRated));
    }
}
