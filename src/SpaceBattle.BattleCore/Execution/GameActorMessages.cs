using System.Text.Json.Serialization;

using SpaceBattle.BattleCore.Abstractions;
using SpaceBattle.Contracts.Identifiers;

namespace SpaceBattle.BattleCore.Execution;

/// <summary>
/// Serializable fleet-targeted battle command buffered in a game's command queue or recorded for replay.
/// </summary>
public sealed record QueuedFleetCommand
{
    [JsonConstructor]
    public QueuedFleetCommand(FleetId fleetId, IBattleCommand command)
    {
        if (fleetId.IsEmpty)
        {
            throw new ArgumentException("FleetId cannot be empty.", nameof(fleetId));
        }

        ArgumentNullException.ThrowIfNull(command);

        var serializable = BattleCommandSerialization.ValidateSerializable(command);
        if (serializable.IsFailure)
        {
            throw new ArgumentException(serializable.Error.Message, nameof(command));
        }

        FleetId = fleetId;
        Command = command;
    }

    public FleetId FleetId { get; }

    public IBattleCommand Command { get; }
}

/// <summary>
/// Internal execution target for polymorphic <see cref="GameActorMessage"/> dispatch without switches.
/// </summary>
internal interface IGameActorMessageTarget
{
    void ApplyFleetCommand(FleetId fleetId, IBattleCommand command, int? expectedTickGeneration);

    void ApplyAdvanceTicks(int tickCount);
}

/// <summary>
/// Polymorphic serializable message processed inside a game actor's single-threaded queue.
/// Preserved verbatim inside JSON server snapshots when shutting down gracefully (LEC05).
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$msg")]
[JsonDerivedType(typeof(SubmitFleetCommandMessage), SubmitFleetCommandMessage.CanonicalType)]
[JsonDerivedType(typeof(AdvanceTickMessage), AdvanceTickMessage.CanonicalType)]
public abstract record GameActorMessage
{
    [JsonIgnore]
    public abstract string MessageType { get; }

    internal abstract void Apply(IGameActorMessageTarget target);
}

/// <summary>
/// Serializable message enqueuing a ship command for a target fleet on the next battle tick.
/// </summary>
public sealed record SubmitFleetCommandMessage : GameActorMessage
{
    public const string CanonicalType = "game.submit_command";

    [JsonConstructor]
    public SubmitFleetCommandMessage(FleetId fleetId, IBattleCommand command, int? expectedTickGeneration = null)
    {
        if (fleetId.IsEmpty)
        {
            throw new ArgumentException("FleetId cannot be empty.", nameof(fleetId));
        }

        ArgumentNullException.ThrowIfNull(command);

        var serializable = BattleCommandSerialization.ValidateSerializable(command);
        if (serializable.IsFailure)
        {
            throw new ArgumentException(serializable.Error.Message, nameof(command));
        }

        if (expectedTickGeneration is < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(expectedTickGeneration),
                expectedTickGeneration,
                "ExpectedTickGeneration cannot be negative.");
        }

        FleetId = fleetId;
        Command = command;
        ExpectedTickGeneration = expectedTickGeneration;
    }

    public FleetId FleetId { get; }

    public IBattleCommand Command { get; }

    public int? ExpectedTickGeneration { get; }

    [JsonIgnore]
    public override string MessageType => CanonicalType;

    internal override void Apply(IGameActorMessageTarget target)
    {
        target.ApplyFleetCommand(FleetId, Command, ExpectedTickGeneration);
    }
}

/// <summary>
/// Serializable message advancing a battle session by one or more deterministic ticks.
/// </summary>
public sealed record AdvanceTickMessage : GameActorMessage
{
    public const string CanonicalType = "game.advance_tick";

    [JsonConstructor]
    public AdvanceTickMessage(int tickCount = 1)
    {
        if (tickCount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tickCount), tickCount, "TickCount must be strictly positive.");
        }

        TickCount = tickCount;
    }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int TickCount { get; }

    [JsonIgnore]
    public override string MessageType => CanonicalType;

    internal override void Apply(IGameActorMessageTarget target)
    {
        target.ApplyAdvanceTicks(TickCount);
    }
}
