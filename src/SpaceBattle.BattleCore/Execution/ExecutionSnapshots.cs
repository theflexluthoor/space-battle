using System.Text.Json.Serialization;

using SpaceBattle.BattleCore.Session;
using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.BattleCore.Execution;

/// <summary>
/// External commands applied on a specific deterministic tick, preserved for exact replay from JSON snapshots.
/// </summary>
public sealed record ExecutedTickCommands
{
    [JsonConstructor]
    public ExecutedTickCommands(int tickNumber, IReadOnlyList<QueuedFleetCommand> commands)
    {
        if (tickNumber < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(tickNumber), tickNumber, "TickNumber must be at least 1.");
        }

        ArgumentNullException.ThrowIfNull(commands);

        QueuedFleetCommand[] copied = new QueuedFleetCommand[commands.Count];
        for (int index = 0; index < commands.Count; index++)
        {
            copied[index] = commands[index]
                ?? throw new ArgumentException("Commands cannot contain null items.", nameof(commands));
        }

        TickNumber = tickNumber;
        Commands = Array.AsReadOnly(copied);
    }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int TickNumber { get; }

    public IReadOnlyList<QueuedFleetCommand> Commands { get; }
}

/// <summary>
/// Serializable JSON snapshot of a hosted game actor including observable state, deterministic command history,
/// and all unprocessed messages/commands still queued at shutdown (LEC05).
/// </summary>
public sealed record GameExecutionSnapshot
{
    [JsonConstructor]
    public GameExecutionSnapshot(
        SessionId sessionId,
        string workerId,
        int currentTick,
        long generation,
        BattleSessionConfig config,
        SectorRadarSnapshot radarSnapshot,
        IReadOnlyList<ExecutedTickCommands> executedCommands,
        IReadOnlyList<GameActorMessage> pendingMessages,
        IReadOnlyList<QueuedFleetCommand> pendingFleetCommands)
    {
        if (sessionId.IsEmpty)
        {
            throw new ArgumentException("SessionId cannot be empty.", nameof(sessionId));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(workerId);

        if (currentTick < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(currentTick), currentTick, "CurrentTick cannot be negative.");
        }

        if (generation < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(generation), generation, "Generation cannot be negative.");
        }

        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(radarSnapshot);

        if (config.SessionId != sessionId || radarSnapshot.SessionId != sessionId)
        {
            throw new ArgumentException("Config and RadarSnapshot must match SessionId.", nameof(sessionId));
        }

        if (radarSnapshot.TickNumber != currentTick)
        {
            throw new ArgumentException("RadarSnapshot.TickNumber must match CurrentTick.", nameof(currentTick));
        }

        SessionId = sessionId;
        WorkerId = workerId.Trim();
        CurrentTick = currentTick;
        Generation = generation;
        Config = config;
        RadarSnapshot = radarSnapshot;
        ExecutedCommands = CopyNonNull(executedCommands, nameof(executedCommands));
        PendingMessages = CopyNonNull(pendingMessages, nameof(pendingMessages));
        PendingFleetCommands = CopyNonNull(pendingFleetCommands, nameof(pendingFleetCommands));
    }

    public SessionId SessionId { get; }

    public string WorkerId { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int CurrentTick { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public long Generation { get; }

    public BattleSessionConfig Config { get; }

    public SectorRadarSnapshot RadarSnapshot { get; }

    public IReadOnlyList<ExecutedTickCommands> ExecutedCommands { get; }

    public IReadOnlyList<GameActorMessage> PendingMessages { get; }

    public IReadOnlyList<QueuedFleetCommand> PendingFleetCommands { get; }

    internal static IReadOnlyList<T> CopyNonNull<T>(IReadOnlyList<T> items, string paramName)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(items, paramName);

        T[] copied = new T[items.Count];
        for (int index = 0; index < items.Count; index++)
        {
            copied[index] = items[index]
                ?? throw new ArgumentException($"{paramName} cannot contain null items.", paramName);
        }

        return Array.AsReadOnly(copied);
    }
}

/// <summary>
/// Full JSON-serializable snapshot of a battle execution server captured during graceful shutdown (LEC05).
/// </summary>
public sealed record ServerExecutionSnapshot
{
    [JsonConstructor]
    public ServerExecutionSnapshot(
        DateTimeOffset capturedAtUtc,
        IReadOnlyList<string> workerIds,
        IReadOnlyList<GameExecutionSnapshot> games)
    {
        if (capturedAtUtc == default)
        {
            throw new ArgumentException("CapturedAtUtc cannot be default.", nameof(capturedAtUtc));
        }

        ArgumentNullException.ThrowIfNull(workerIds);
        ArgumentNullException.ThrowIfNull(games);

        string[] copiedWorkers = new string[workerIds.Count];
        HashSet<string> uniqueWorkers = new(StringComparer.Ordinal);
        for (int index = 0; index < workerIds.Count; index++)
        {
            string? workerId = workerIds[index];
            if (string.IsNullOrWhiteSpace(workerId))
            {
                throw new ArgumentException("WorkerIds cannot contain null or whitespace values.", nameof(workerIds));
            }

            string trimmed = workerId.Trim();
            if (!uniqueWorkers.Add(trimmed))
            {
                throw new ArgumentException($"Duplicate WorkerId '{trimmed}' in server snapshot.", nameof(workerIds));
            }

            copiedWorkers[index] = trimmed;
        }

        GameExecutionSnapshot[] copiedGames = new GameExecutionSnapshot[games.Count];
        HashSet<SessionId> uniqueSessions = [];
        for (int index = 0; index < games.Count; index++)
        {
            GameExecutionSnapshot? game = games[index];
            if (game is null)
            {
                throw new ArgumentException("Games cannot contain null entries.", nameof(games));
            }

            if (!uniqueSessions.Add(game.SessionId))
            {
                throw new ArgumentException($"Duplicate SessionId '{game.SessionId}' in server snapshot.", nameof(games));
            }

            copiedGames[index] = game;
        }

        Array.Sort(copiedWorkers, StringComparer.Ordinal);
        Array.Sort(copiedGames, static (left, right) => left.SessionId.CompareTo(right.SessionId));

        CapturedAtUtc = capturedAtUtc.ToUniversalTime();
        WorkerIds = Array.AsReadOnly(copiedWorkers);
        Games = Array.AsReadOnly(copiedGames);
    }

    public DateTimeOffset CapturedAtUtc { get; }

    public IReadOnlyList<string> WorkerIds { get; }

    public IReadOnlyList<GameExecutionSnapshot> Games { get; }
}
