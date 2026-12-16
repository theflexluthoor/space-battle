using System.Globalization;
using System.Text.Json.Serialization;

namespace SpaceBattle.Contracts.Identifiers;

/// <summary>
/// Strongly typed unique identifier for a fleet participating in a battle.
/// </summary>
[JsonConverter(typeof(FleetIdJsonConverter))]
public readonly record struct FleetId : IComparable<FleetId>
{
    private FleetId(Guid value)
    {
        Value = value;
    }

    public Guid Value { get; }

    [JsonIgnore]
    public bool IsEmpty => Value == Guid.Empty;

    public static FleetId New()
    {
        return new FleetId(Guid.NewGuid());
    }

    public static FleetId From(Guid value)
    {
        if (value == Guid.Empty)
        {
            throw new ArgumentException("FleetId cannot be empty.", nameof(value));
        }

        return new FleetId(value);
    }

    public static FleetId Parse(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        return From(Guid.Parse(value, CultureInfo.InvariantCulture));
    }

    public int CompareTo(FleetId other)
    {
        return Value.CompareTo(other.Value);
    }

    public static bool operator <(FleetId left, FleetId right)
    {
        return left.CompareTo(right) < 0;
    }

    public static bool operator <=(FleetId left, FleetId right)
    {
        return left.CompareTo(right) <= 0;
    }

    public static bool operator >(FleetId left, FleetId right)
    {
        return left.CompareTo(right) > 0;
    }

    public static bool operator >=(FleetId left, FleetId right)
    {
        return left.CompareTo(right) >= 0;
    }

    public override string ToString()
    {
        return Value.ToString("D", CultureInfo.InvariantCulture);
    }
}
