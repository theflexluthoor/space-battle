using System.Globalization;
using System.Text.Json.Serialization;

namespace SpaceBattle.Contracts.Identifiers;

/// <summary>
/// Strongly typed unique identifier for a launched missile entity.
/// </summary>
[JsonConverter(typeof(MissileIdJsonConverter))]
public readonly record struct MissileId : IComparable<MissileId>
{
    private MissileId(Guid value)
    {
        Value = value;
    }

    public Guid Value { get; }

    [JsonIgnore]
    public bool IsEmpty => Value == Guid.Empty;

    public static MissileId New()
    {
        return new MissileId(Guid.NewGuid());
    }

    public static MissileId From(Guid value)
    {
        if (value == Guid.Empty)
        {
            throw new ArgumentException("MissileId cannot be empty.", nameof(value));
        }

        return new MissileId(value);
    }

    public static MissileId Parse(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        return From(Guid.Parse(value, CultureInfo.InvariantCulture));
    }

    public int CompareTo(MissileId other)
    {
        return Value.CompareTo(other.Value);
    }

    public static bool operator <(MissileId left, MissileId right)
    {
        return left.CompareTo(right) < 0;
    }

    public static bool operator <=(MissileId left, MissileId right)
    {
        return left.CompareTo(right) <= 0;
    }

    public static bool operator >(MissileId left, MissileId right)
    {
        return left.CompareTo(right) > 0;
    }

    public static bool operator >=(MissileId left, MissileId right)
    {
        return left.CompareTo(right) >= 0;
    }

    public override string ToString()
    {
        return Value.ToString("D", CultureInfo.InvariantCulture);
    }
}
