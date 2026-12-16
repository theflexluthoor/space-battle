using System.Text.Json.Serialization;

namespace SpaceBattle.BattleCore.Catalogs;

/// <summary>
/// Strongly typed canonical identifier for a weapon specification inside BattleCore.
/// </summary>
[JsonConverter(typeof(WeaponTypeIdJsonConverter))]
public readonly record struct WeaponTypeId : IComparable<WeaponTypeId>
{
    private readonly string? _value;

    private WeaponTypeId(string value)
    {
        _value = value;
    }

    public string Value => _value ?? string.Empty;

    [JsonIgnore]
    public bool IsEmpty => string.IsNullOrWhiteSpace(_value);

    public static WeaponTypeId Create(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        return new WeaponTypeId(value.Trim());
    }

    public bool Equals(WeaponTypeId other)
    {
        return string.Equals(Value, other.Value, StringComparison.Ordinal);
    }

    public override int GetHashCode()
    {
        return StringComparer.Ordinal.GetHashCode(Value);
    }

    public int CompareTo(WeaponTypeId other)
    {
        return string.Compare(Value, other.Value, StringComparison.Ordinal);
    }

    public static bool operator <(WeaponTypeId left, WeaponTypeId right)
    {
        return left.CompareTo(right) < 0;
    }

    public static bool operator <=(WeaponTypeId left, WeaponTypeId right)
    {
        return left.CompareTo(right) <= 0;
    }

    public static bool operator >(WeaponTypeId left, WeaponTypeId right)
    {
        return left.CompareTo(right) > 0;
    }

    public static bool operator >=(WeaponTypeId left, WeaponTypeId right)
    {
        return left.CompareTo(right) >= 0;
    }

    public override string ToString()
    {
        return Value;
    }
}
