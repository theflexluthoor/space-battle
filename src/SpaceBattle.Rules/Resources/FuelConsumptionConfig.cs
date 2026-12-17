using System.Text.Json.Serialization;

using SpaceBattle.Contracts.Results;

namespace SpaceBattle.Rules.Resources;

/// <summary>
/// Immutable configuration specifying fuel costs for ship movement and rotation maneuvers (Flows 4.1, 4.2).
/// </summary>
[JsonConverter(typeof(FuelConsumptionConfigJsonConverter))]
public readonly record struct FuelConsumptionConfig
{
    public static readonly FuelConsumptionConfig Standard = new(moveCost: 2, rotateCostPerStep: 1, isInitialized: true);

    private FuelConsumptionConfig(int moveCost, int rotateCostPerStep, bool isInitialized)
    {
        MoveCost = moveCost;
        RotateCostPerStep = rotateCostPerStep;
        IsInitialized = isInitialized;
    }

    public int MoveCost { get; }

    public int RotateCostPerStep { get; }

    [JsonIgnore]
    public bool IsInitialized { get; }

    public static DomainResult<FuelConsumptionConfig> Create(int moveCost, int rotateCostPerStep)
    {
        if (moveCost < 0)
        {
            return DomainResult.Failure<FuelConsumptionConfig>(
                "FuelConfig.NegativeMoveCost",
                "Move fuel cost cannot be negative.");
        }

        if (rotateCostPerStep < 0)
        {
            return DomainResult.Failure<FuelConsumptionConfig>(
                "FuelConfig.NegativeRotateCost",
                "Rotate fuel cost per step cannot be negative.");
        }

        return DomainResult.Success(new FuelConsumptionConfig(moveCost, rotateCostPerStep, isInitialized: true));
    }
}
