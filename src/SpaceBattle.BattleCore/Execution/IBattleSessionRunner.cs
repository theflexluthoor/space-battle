using SpaceBattle.BattleCore.Abstractions;
using SpaceBattle.BattleCore.Session;
using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Execution;

/// <summary>
/// Asynchronous runner contract for interacting with a thread-confined <see cref="BattleSession"/>
/// via an Active Object / Deadlock-Free Proxy supporting live thread migration.
/// </summary>
public interface IBattleSessionRunner
{
    SessionId SessionId { get; }

    string CurrentWorkerId { get; }

    int LastExecutedThreadId { get; }

    long MigrationGeneration { get; }

    Task<DomainResult<TickExecutionReport>> StepTickAsync(CancellationToken cancellationToken = default);

    Task<DomainResult> SubmitCommandAsync(
        FleetId fleetId,
        IBattleCommand command,
        CancellationToken cancellationToken = default);

    Task<SectorRadarSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default);

    Task<DomainResult<BattleSessionMigratedEvent>> MigrateToAsync(
        BattleWorker targetWorker,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<IDomainEvent>> DrainMigrationEventsAsync(CancellationToken cancellationToken = default);
}
