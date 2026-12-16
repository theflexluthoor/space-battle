using System.Text.Json.Serialization;

namespace SpaceBattle.Contracts.Identifiers;

/// <summary>
/// Strongly typed canonical identifier for a rule plugin (e.g. "rules.fuel").
/// Used for deterministic tie-breaking in the rule execution pipeline.
/// </summary>
[JsonConverter(typeof(RuleIdJsonConverter))]
public readonly record struct RuleId : IComparable<RuleId>
{
    private readonly string? _value;

    private RuleId(string value)
    {
        _value = value;
    }

    public string Value => _value ?? string.Empty;

    [JsonIgnore]
    public bool IsEmpty => string.IsNullOrWhiteSpace(_value);

    public static RuleId Create(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        return new RuleId(value.Trim());
    }

    public bool Equals(RuleId other)
    {
        return string.Equals(Value, other.Value, StringComparison.Ordinal);
    }

    public override int GetHashCode()
    {
        return StringComparer.Ordinal.GetHashCode(Value);
    }

    public int CompareTo(RuleId other)
    {
        return string.Compare(Value, other.Value, StringComparison.Ordinal);
    }

    public static bool operator <(RuleId left, RuleId right)
    {
        return left.CompareTo(right) < 0;
    }

    public static bool operator <=(RuleId left, RuleId right)
    {
        return left.CompareTo(right) <= 0;
    }

    public static bool operator >(RuleId left, RuleId right)
    {
        return left.CompareTo(right) > 0;
    }

    public static bool operator >=(RuleId left, RuleId right)
    {
        return left.CompareTo(right) >= 0;
    }

    public override string ToString()
    {
        return Value;
    }
}
