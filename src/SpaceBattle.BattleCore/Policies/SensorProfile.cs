using System.Text.Json.Serialization;

using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Policies;

/// <summary>
/// Immutable configuration profile for fleet sensors and periodic visibility recalculation (Flow 3.12).
/// </summary>
[JsonConverter(typeof(SensorProfileJsonConverter))]
public readonly record struct SensorProfile
{
    private SensorProfile(double visionRadius, int refreshIntervalTicks)
    {
        VisionRadius = visionRadius;
        RefreshIntervalTicks = refreshIntervalTicks;
    }

    public double VisionRadius { get; }

    public int RefreshIntervalTicks { get; }

    [JsonIgnore]
    public bool IsInitialized => VisionRadius > 0.0 && RefreshIntervalTicks >= 1;

    public static DomainResult<SensorProfile> Create(double visionRadius, int refreshIntervalTicks)
    {
        if (!double.IsFinite(visionRadius) || visionRadius <= 0.0)
        {
            return DomainResult.Failure<SensorProfile>(
                "SensorProfile.InvalidVisionRadius",
                "VisionRadius must be a finite positive number.");
        }

        if (refreshIntervalTicks < 1)
        {
            return DomainResult.Failure<SensorProfile>(
                "SensorProfile.InvalidRefreshInterval",
                "RefreshIntervalTicks must be at least 1.");
        }

        return DomainResult.Success(new SensorProfile(visionRadius, refreshIntervalTicks));
    }

    public bool ShouldRefreshOnTick(int tickNumber)
    {
        return IsInitialized && tickNumber >= 0 && (tickNumber % RefreshIntervalTicks) == 0;
    }
}
