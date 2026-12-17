using System.Text.Json.Serialization;

using SpaceBattle.Contracts.Results;

namespace SpaceBattle.Rules.Refueling;

/// <summary>
/// Immutable configuration governing a refueler unit's tank, docking envelope, speed,
/// and deadlock-avoidance timeouts (Flow 4.6, HS-8).
/// </summary>
[JsonConverter(typeof(RefuelerConfigJsonConverter))]
public readonly record struct RefuelerConfig
{
    public static readonly RefuelerConfig Standard = new(
        fuelCapacity: 40,
        dockingRadius: 8.0,
        speed: 6.0,
        transferPortion: 10,
        lowFuelThresholdRatio: 0.5,
        maxApproachTicks: 4,
        cooldownTicks: 3,
        isInitialized: true);

    private RefuelerConfig(
        int fuelCapacity,
        double dockingRadius,
        double speed,
        int transferPortion,
        double lowFuelThresholdRatio,
        int maxApproachTicks,
        int cooldownTicks,
        bool isInitialized)
    {
        FuelCapacity = fuelCapacity;
        DockingRadius = dockingRadius;
        Speed = speed;
        TransferPortion = transferPortion;
        LowFuelThresholdRatio = lowFuelThresholdRatio;
        MaxApproachTicks = maxApproachTicks;
        CooldownTicks = cooldownTicks;
        IsInitialized = isInitialized;
    }

    public int FuelCapacity { get; }

    public double DockingRadius { get; }

    public double Speed { get; }

    public int TransferPortion { get; }

    public double LowFuelThresholdRatio { get; }

    public int MaxApproachTicks { get; }

    public int CooldownTicks { get; }

    public bool IsInitialized { get; }

    public static DomainResult<RefuelerConfig> Create(
        int fuelCapacity,
        double dockingRadius,
        double speed,
        int transferPortion,
        double lowFuelThresholdRatio,
        int maxApproachTicks,
        int cooldownTicks)
    {
        if (fuelCapacity <= 0)
        {
            return DomainResult.Failure<RefuelerConfig>(
                "RefuelerConfig.InvalidFuelCapacity",
                "Refueler fuel capacity must be strictly positive.");
        }

        if (!double.IsFinite(dockingRadius) || dockingRadius <= 0.0)
        {
            return DomainResult.Failure<RefuelerConfig>(
                "RefuelerConfig.InvalidDockingRadius",
                "Docking radius R_dock must be a strictly positive finite number.");
        }

        if (!double.IsFinite(speed) || speed <= 0.0)
        {
            return DomainResult.Failure<RefuelerConfig>(
                "RefuelerConfig.InvalidSpeed",
                "Refueler speed must be a strictly positive finite number.");
        }

        if (transferPortion <= 0)
        {
            return DomainResult.Failure<RefuelerConfig>(
                "RefuelerConfig.InvalidTransferPortion",
                "Transfer portion must be strictly positive.");
        }

        if (!double.IsFinite(lowFuelThresholdRatio) || lowFuelThresholdRatio <= 0.0 || lowFuelThresholdRatio > 1.0)
        {
            return DomainResult.Failure<RefuelerConfig>(
                "RefuelerConfig.InvalidLowFuelThresholdRatio",
                "Low fuel threshold ratio must be a finite number in (0, 1].");
        }

        if (maxApproachTicks <= 0)
        {
            return DomainResult.Failure<RefuelerConfig>(
                "RefuelerConfig.InvalidMaxApproachTicks",
                "MaxApproachTicks must be strictly positive.");
        }

        if (cooldownTicks <= 0)
        {
            return DomainResult.Failure<RefuelerConfig>(
                "RefuelerConfig.InvalidCooldownTicks",
                "CooldownTicks must be strictly positive.");
        }

        return DomainResult.Success(new RefuelerConfig(
            fuelCapacity,
            dockingRadius,
            speed,
            transferPortion,
            lowFuelThresholdRatio,
            maxApproachTicks,
            cooldownTicks,
            isInitialized: true));
    }
}
