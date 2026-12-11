using System.Globalization;
using System.Text.Json.Serialization;

namespace SpaceBattle.Rules.Meteorites;

/// <summary>
/// Strongly typed unique identifier for a meteorite entity in the battle environment (Flow 4.4).
/// </summary>
[JsonConverter(typeof(MeteoriteIdJsonConverter))]
public readonly record struct MeteoriteId : IComparable<MeteoriteId>
{
    private MeteoriteId(Guid value)
    {
        Value = value;
    }

    public Guid Value { get; }

    public bool IsEmpty => Value == Guid.Empty;

    public static MeteoriteId New()
    {
        return new MeteoriteId(Guid.NewGuid());
    }

    public static MeteoriteId From(Guid value)
    {
        if (value == Guid.Empty)
        {
            throw new ArgumentException("MeteoriteId cannot be empty.", nameof(value));
        }

        return new MeteoriteId(value);
    }

    public static MeteoriteId Parse(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        return From(Guid.Parse(value, CultureInfo.InvariantCulture));
    }

    public int CompareTo(MeteoriteId other)
    {
        return Value.CompareTo(other.Value);
    }

    public static bool operator <(MeteoriteId left, MeteoriteId right)
    {
        return left.CompareTo(right) < 0;
    }

    public static bool operator <=(MeteoriteId left, MeteoriteId right)
    {
        return left.CompareTo(right) <= 0;
    }

    public static bool operator >(MeteoriteId left, MeteoriteId right)
    {
        return left.CompareTo(right) > 0;
    }

    public static bool operator >=(MeteoriteId left, MeteoriteId right)
    {
        return left.CompareTo(right) >= 0;
    }

    public override string ToString()
    {
        return Value.ToString("D", CultureInfo.InvariantCulture);
    }
}
