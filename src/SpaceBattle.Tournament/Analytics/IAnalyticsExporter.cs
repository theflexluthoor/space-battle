using SpaceBattle.Tournament.Leaderboard;

namespace SpaceBattle.Tournament.Analytics;

/// <summary>
/// External analytics boundary port (abstraction over ClickHouse Analytics, Flows 5.2 and 5.4).
/// Always invoked outside leaderboard synchronization locks to prevent cross-boundary deadlocks (HS-11).
/// </summary>
public interface IAnalyticsExporter
{
    void ExportLeaderboardSnapshot(LeaderboardSnapshot snapshot);

    void ExportSeasonFinalStandings(SeasonFinalStandings finalStandings);
}
