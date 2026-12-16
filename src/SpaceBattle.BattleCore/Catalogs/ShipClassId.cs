using System.Text.Json.Serialization;

namespace SpaceBattle.BattleCore.Catalogs;

/// <summary>
/// Strongly typed canonical identifier for a ship class specification inside BattleCore.
/// </summary>
[JsonConverter(typeof(ShipClassIdJsonConverter))]
public readonly record struct ShipClassId : IComparable<ShipClassId>
{
    private readonly string? _value;

    private ShipClassId(string value)
    {
        _value = value;
    }

    public string Value => _value ?? string.Empty;

    [JsonIgnore]
    public bool IsEmpty => string.IsNullOrWhiteSpace(_value);

    public static ShipClassId Create(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        return new ShipClassId(value.Trim());
    }

    public bool Equals(ShipClassId other)
    {
        return string.Equals(Value, other.Value, StringComparison.Ordinal);
    }

    public override int GetHashCode()
    {
        return StringComparer.Ordinal.GetHashCode(Value);
    }

    public int CompareTo(ShipClassId other)
    {
        return string.Compare(Value, other.Value, StringComparison.Ordinal);
    }

    public static bool operator <(ShipClassId left, ShipClassId right)
    {
        return left.CompareTo(right) < 0;
    }

    public static bool operator <=(ShipClassId left, ShipClassId right)
    {
        return left.CompareTo(right) <= 0;
    }

    public static bool operator >(ShipClassId left, ShipClassId right)
    {
        return left.CompareTo(right) > 0;
    }

    public static bool operator >=(ShipClassId left, ShipClassId right)
    {
        return left.CompareTo(right) >= 0;
    }

    public override string ToString()
    {
        return Value;
    }
}
