using System.Globalization;
using System.Text.Json.Serialization;

namespace SpaceBattle.Contracts.Identifiers;

/// <summary>
/// Strongly typed unique identifier for a space ship entity.
/// </summary>
[JsonConverter(typeof(ShipIdJsonConverter))]
public readonly record struct ShipId : IComparable<ShipId>
{
    private ShipId(Guid value)
    {
        Value = value;
    }

    public Guid Value { get; }

    [JsonIgnore]
    public bool IsEmpty => Value == Guid.Empty;

    public static ShipId New()
    {
        return new ShipId(Guid.NewGuid());
    }

    public static ShipId From(Guid value)
    {
        if (value == Guid.Empty)
        {
            throw new ArgumentException("ShipId cannot be empty.", nameof(value));
        }

        return new ShipId(value);
    }

    public static ShipId Parse(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        return From(Guid.Parse(value, CultureInfo.InvariantCulture));
    }

    public int CompareTo(ShipId other)
    {
        return Value.CompareTo(other.Value);
    }

    public static bool operator <(ShipId left, ShipId right)
    {
        return left.CompareTo(right) < 0;
    }

    public static bool operator <=(ShipId left, ShipId right)
    {
        return left.CompareTo(right) <= 0;
    }

    public static bool operator >(ShipId left, ShipId right)
    {
        return left.CompareTo(right) > 0;
    }

    public static bool operator >=(ShipId left, ShipId right)
    {
        return left.CompareTo(right) >= 0;
    }

    public override string ToString()
    {
        return Value.ToString("D", CultureInfo.InvariantCulture);
    }
}
