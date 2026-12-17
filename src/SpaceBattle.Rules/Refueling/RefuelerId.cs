using System.Globalization;
using System.Text.Json.Serialization;

namespace SpaceBattle.Rules.Refueling;

/// <summary>
/// Strongly typed unique identifier for a refueler support unit (Flow 4.6).
/// </summary>
[JsonConverter(typeof(RefuelerIdJsonConverter))]
public readonly record struct RefuelerId : IComparable<RefuelerId>
{
    private RefuelerId(Guid value)
    {
        Value = value;
    }

    public Guid Value { get; }

    public bool IsEmpty => Value == Guid.Empty;

    public static RefuelerId New()
    {
        return new RefuelerId(Guid.NewGuid());
    }

    public static RefuelerId From(Guid value)
    {
        if (value == Guid.Empty)
        {
            throw new ArgumentException("RefuelerId cannot be empty.", nameof(value));
        }

        return new RefuelerId(value);
    }

    public static RefuelerId Parse(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        return From(Guid.Parse(value, CultureInfo.InvariantCulture));
    }

    public int CompareTo(RefuelerId other)
    {
        return Value.CompareTo(other.Value);
    }

    public static bool operator <(RefuelerId left, RefuelerId right)
    {
        return left.CompareTo(right) < 0;
    }

    public static bool operator <=(RefuelerId left, RefuelerId right)
    {
        return left.CompareTo(right) <= 0;
    }

    public static bool operator >(RefuelerId left, RefuelerId right)
    {
        return left.CompareTo(right) > 0;
    }

    public static bool operator >=(RefuelerId left, RefuelerId right)
    {
        return left.CompareTo(right) >= 0;
    }

    public override string ToString()
    {
        return Value.ToString("D", CultureInfo.InvariantCulture);
    }
}
