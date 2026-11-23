using System.Globalization;

namespace SpaceBattle.Contracts.Identifiers;

/// <summary>
/// Strongly typed unique identifier for a player.
/// </summary>
public readonly record struct PlayerId : IComparable<PlayerId>
{
    private PlayerId(Guid value)
    {
        Value = value;
    }

    public Guid Value { get; }

    public bool IsEmpty => Value == Guid.Empty;

    public static PlayerId New()
    {
        return new PlayerId(Guid.NewGuid());
    }

    public static PlayerId From(Guid value)
    {
        if (value == Guid.Empty)
        {
            throw new ArgumentException("PlayerId cannot be empty.", nameof(value));
        }

        return new PlayerId(value);
    }

    public static PlayerId Parse(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        return From(Guid.Parse(value, CultureInfo.InvariantCulture));
    }

    public int CompareTo(PlayerId other)
    {
        return Value.CompareTo(other.Value);
    }

    public static bool operator <(PlayerId left, PlayerId right)
    {
        return left.CompareTo(right) < 0;
    }

    public static bool operator <=(PlayerId left, PlayerId right)
    {
        return left.CompareTo(right) <= 0;
    }

    public static bool operator >(PlayerId left, PlayerId right)
    {
        return left.CompareTo(right) > 0;
    }

    public static bool operator >=(PlayerId left, PlayerId right)
    {
        return left.CompareTo(right) >= 0;
    }

    public override string ToString()
    {
        return Value.ToString("D", CultureInfo.InvariantCulture);
    }
}
