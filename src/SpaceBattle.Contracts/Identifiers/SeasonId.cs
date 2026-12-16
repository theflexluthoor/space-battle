using System.Text.Json.Serialization;

namespace SpaceBattle.Contracts.Identifiers;

/// <summary>
/// Strongly typed canonical identifier for a tournament season (e.g. "2026-S1").
/// </summary>
[JsonConverter(typeof(SeasonIdJsonConverter))]
public readonly record struct SeasonId : IComparable<SeasonId>
{
    private readonly string? _value;

    private SeasonId(string value)
    {
        _value = value;
    }

    public string Value => _value ?? string.Empty;

    [JsonIgnore]
    public bool IsEmpty => string.IsNullOrWhiteSpace(_value);

    public static SeasonId Create(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        return new SeasonId(value.Trim());
    }

    public bool Equals(SeasonId other)
    {
        return string.Equals(Value, other.Value, StringComparison.Ordinal);
    }

    public override int GetHashCode()
    {
        return StringComparer.Ordinal.GetHashCode(Value);
    }

    public int CompareTo(SeasonId other)
    {
        return string.Compare(Value, other.Value, StringComparison.Ordinal);
    }

    public static bool operator <(SeasonId left, SeasonId right)
    {
        return left.CompareTo(right) < 0;
    }

    public static bool operator <=(SeasonId left, SeasonId right)
    {
        return left.CompareTo(right) <= 0;
    }

    public static bool operator >(SeasonId left, SeasonId right)
    {
        return left.CompareTo(right) > 0;
    }

    public static bool operator >=(SeasonId left, SeasonId right)
    {
        return left.CompareTo(right) >= 0;
    }

    public override string ToString()
    {
        return Value;
    }
}
