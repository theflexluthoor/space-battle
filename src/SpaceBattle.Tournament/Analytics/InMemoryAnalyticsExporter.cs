using SpaceBattle.Tournament.Leaderboard;

namespace SpaceBattle.Tournament.Analytics;

/// <summary>
/// Thread-safe in-memory adapter for <see cref="IAnalyticsExporter"/> capturing exported leaderboard snapshots and final standings.
/// </summary>
public sealed class InMemoryAnalyticsExporter : IAnalyticsExporter
{
    private readonly Lock _syncLock = new();
    private readonly List<LeaderboardSnapshot> _exportedSnapshots = [];
    private readonly List<SeasonFinalStandings> _exportedFinalStandings = [];

    public IReadOnlyList<LeaderboardSnapshot> ExportedSnapshots
    {
        get
        {
            using (_syncLock.EnterScope())
            {
                return Array.AsReadOnly(_exportedSnapshots.ToArray());
            }
        }
    }

    public IReadOnlyList<SeasonFinalStandings> ExportedFinalStandings
    {
        get
        {
            using (_syncLock.EnterScope())
            {
                return Array.AsReadOnly(_exportedFinalStandings.ToArray());
            }
        }
    }

    public void ExportLeaderboardSnapshot(LeaderboardSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        using (_syncLock.EnterScope())
        {
            _exportedSnapshots.Add(snapshot);
        }
    }

    public void ExportSeasonFinalStandings(SeasonFinalStandings finalStandings)
    {
        ArgumentNullException.ThrowIfNull(finalStandings);

        using (_syncLock.EnterScope())
        {
            _exportedFinalStandings.Add(finalStandings);
        }
    }
}
