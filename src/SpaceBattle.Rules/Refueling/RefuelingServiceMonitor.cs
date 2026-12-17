using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;

using SpaceBattle.Contracts.Results;

namespace SpaceBattle.Rules.Refueling;

/// <summary>
/// Immutable canonically ordered Read Model summarizing active refueler units, reserves,
/// completed transfers, and deadlock-avoidance aborts (Flow 4.6, HS-8; Context 6 telemetry support).
/// </summary>
[JsonConverter(typeof(RefuelingServiceMonitorJsonConverter))]
public sealed record RefuelingServiceMonitor
{
    private readonly ReadOnlyCollection<RefuelerTelemetry> _refuelers;
    private readonly Dictionary<RefuelerId, RefuelerTelemetry> _refuelersById;

    private RefuelingServiceMonitor(
        int tickNumber,
        RefuelerTelemetry[] refuelers,
        Dictionary<RefuelerId, RefuelerTelemetry> refuelersById,
        int totalFuelReserve,
        int totalFuelTransferred,
        int totalCompletedTransfers,
        int totalAbortedAttempts)
    {
        TickNumber = tickNumber;
        _refuelers = Array.AsReadOnly(refuelers);
        _refuelersById = refuelersById;
        TotalFuelReserve = totalFuelReserve;
        TotalFuelTransferred = totalFuelTransferred;
        TotalCompletedTransfers = totalCompletedTransfers;
        TotalAbortedAttempts = totalAbortedAttempts;
    }

    public int TickNumber { get; }

    public IReadOnlyList<RefuelerTelemetry> Refuelers => _refuelers;

    [JsonIgnore]
    public int TotalFuelReserve { get; }

    [JsonIgnore]
    public int TotalFuelTransferred { get; }

    [JsonIgnore]
    public int TotalCompletedTransfers { get; }

    [JsonIgnore]
    public int TotalAbortedAttempts { get; }

    public static RefuelingServiceMonitor Capture(RefuelerAutopilot autopilot, int tickNumber)
    {
        ArgumentNullException.ThrowIfNull(autopilot);

        if (tickNumber < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tickNumber), tickNumber, "Tick number cannot be negative.");
        }

        IReadOnlyList<RefuelerUnit> units = autopilot.Units;
        RefuelerTelemetry[] snapshots = new RefuelerTelemetry[units.Count];
        Dictionary<RefuelerId, RefuelerTelemetry> lookup = new(units.Count);
        int totalReserve = 0;
        int totalTransferred = 0;
        int totalCompleted = 0;
        int totalAborted = 0;

        for (int i = 0; i < units.Count; i++)
        {
            RefuelerTelemetry telemetry = units[i].ToTelemetry();
            snapshots[i] = telemetry;
            lookup.Add(telemetry.RefuelerId, telemetry);
            totalReserve += telemetry.FuelReserve;
            totalTransferred += telemetry.TotalFuelTransferred;
            totalCompleted += telemetry.CompletedTransfersCount;
            totalAborted += telemetry.AbortedAttemptsCount;
        }

        return new RefuelingServiceMonitor(
            tickNumber,
            snapshots,
            lookup,
            totalReserve,
            totalTransferred,
            totalCompleted,
            totalAborted);
    }

    public bool TryGetRefueler(RefuelerId refuelerId, [NotNullWhen(true)] out RefuelerTelemetry? telemetry)
    {
        return _refuelersById.TryGetValue(refuelerId, out telemetry);
    }

    internal static DomainResult<RefuelingServiceMonitor> Restore(
        int tickNumber,
        IReadOnlyList<RefuelerTelemetry>? refuelers)
    {
        if (tickNumber < 0)
        {
            return DomainResult.Failure<RefuelingServiceMonitor>(
                "RefuelingServiceMonitor.NegativeTick",
                "Tick number cannot be negative.");
        }

        if (refuelers is null)
        {
            return DomainResult.Failure<RefuelingServiceMonitor>(
                "RefuelingServiceMonitor.NullRefuelers",
                "Refuelers collection cannot be null.");
        }

        Dictionary<RefuelerId, RefuelerTelemetry> lookup = new(refuelers.Count);
        int totalReserve = 0;
        int totalTransferred = 0;
        int totalCompleted = 0;
        int totalAborted = 0;

        for (int i = 0; i < refuelers.Count; i++)
        {
            RefuelerTelemetry? entry = refuelers[i];
            if (entry is null)
            {
                return DomainResult.Failure<RefuelingServiceMonitor>(
                    "RefuelingServiceMonitor.NullRefuelerEntry",
                    "Refuelers collection cannot contain null elements.");
            }

            if (!lookup.TryAdd(entry.RefuelerId, entry))
            {
                return DomainResult.Failure<RefuelingServiceMonitor>(
                    "RefuelingServiceMonitor.DuplicateRefuelerId",
                    $"Duplicate refueler '{entry.RefuelerId}' in RefuelingServiceMonitor.");
            }

            totalReserve += entry.FuelReserve;
            totalTransferred += entry.TotalFuelTransferred;
            totalCompleted += entry.CompletedTransfersCount;
            totalAborted += entry.AbortedAttemptsCount;
        }

        RefuelerTelemetry[] ordered = lookup.Values
            .OrderBy(static entry => entry.RefuelerId)
            .ToArray();

        return DomainResult.Success(new RefuelingServiceMonitor(
            tickNumber,
            ordered,
            lookup,
            totalReserve,
            totalTransferred,
            totalCompleted,
            totalAborted));
    }
}
