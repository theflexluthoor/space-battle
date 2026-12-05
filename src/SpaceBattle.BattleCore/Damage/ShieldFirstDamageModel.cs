using SpaceBattle.BattleCore.Primitives;
using SpaceBattle.Contracts.Events;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Damage;

/// <summary>
/// Default domain service implementing Flow 3.9:
/// when shields are above zero they absorb incoming damage first, with any overflow applied to hull.
/// </summary>
public sealed class ShieldFirstDamageModel : IDamageModel
{
    private readonly List<IDomainEvent> _domainEvents = [];
    private readonly TimeProvider _timeProvider;

    public ShieldFirstDamageModel(TimeProvider timeProvider)
        : this(DamageModelConfig.Standard, timeProvider)
    {
    }

    private ShieldFirstDamageModel(DamageModelConfig configuration, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);

        Configuration = configuration;
        _timeProvider = timeProvider;
    }

    public DamageModelConfig Configuration { get; private set; }

    public IReadOnlyList<IDomainEvent> DomainEvents => _domainEvents;

    public static DomainResult<ShieldFirstDamageModel> Create(
        DamageModelConfig configuration,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);

        if (!configuration.IsInitialized)
        {
            return DomainResult.Failure<ShieldFirstDamageModel>(
                "DamageModel.UninitializedConfig",
                "DamageModelConfig must be initialized before creating a damage model.");
        }

        ShieldFirstDamageModel model = new(configuration, timeProvider);
        model.RecordConfiguredEvent(configuration);
        return DomainResult.Success(model);
    }

    public DomainResult Configure(DamageModelConfig configuration)
    {
        if (!configuration.IsInitialized)
        {
            return DomainResult.Failure(
                "DamageModel.UninitializedConfig",
                "DamageModelConfig must be initialized.");
        }

        Configuration = configuration;
        RecordConfiguredEvent(configuration);
        return DomainResult.Success();
    }

    public DomainResult<DamageBreakdown> CalculateDamage(int rawDamage, HitPoints currentShield)
    {
        if (rawDamage < 0)
        {
            return DomainResult.Failure<DamageBreakdown>(
                "DamageModel.NegativeDamage",
                "Incoming damage cannot be negative.");
        }

        if (rawDamage == 0)
        {
            return DomainResult.Success(new DamageBreakdown(0, 0, 0));
        }

        int directHullRaw = (int)Math.Round(
            rawDamage * Configuration.ShieldPenetrationRatio,
            MidpointRounding.AwayFromZero);

        int shieldTargetedRaw = rawDamage - directHullRaw;

        if (currentShield.Current > 0 && shieldTargetedRaw > 0)
        {
            int scaledShieldDamage = (int)Math.Round(
                shieldTargetedRaw * Configuration.ShieldMultiplier,
                MidpointRounding.AwayFromZero);

            int shieldApplied = Math.Min(currentShield.Current, scaledShieldDamage);
            int overflowRaw = 0;

            if (scaledShieldDamage > currentShield.Current)
            {
                double unabsorbedRatio = (double)(scaledShieldDamage - currentShield.Current) / scaledShieldDamage;
                overflowRaw = (int)Math.Round(
                    shieldTargetedRaw * unabsorbedRatio,
                    MidpointRounding.AwayFromZero);
            }

            int hullApplied = (int)Math.Round(
                (directHullRaw + overflowRaw) * Configuration.HullMultiplier,
                MidpointRounding.AwayFromZero);

            return DomainResult.Success(new DamageBreakdown(shieldApplied, hullApplied, rawDamage));
        }

        int directHullApplied = (int)Math.Round(
            rawDamage * Configuration.HullMultiplier,
            MidpointRounding.AwayFromZero);

        return DomainResult.Success(new DamageBreakdown(0, directHullApplied, rawDamage));
    }

    public void ClearDomainEvents()
    {
        _domainEvents.Clear();
    }

    private void RecordConfiguredEvent(DamageModelConfig configuration)
    {
        _domainEvents.Add(new DamageModelConfiguredEvent(
            Guid.NewGuid(),
            _timeProvider.GetUtcNow(),
            configuration));
    }
}
