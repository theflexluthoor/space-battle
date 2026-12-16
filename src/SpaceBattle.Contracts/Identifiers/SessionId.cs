using System.Globalization;
using System.Text.Json.Serialization;

namespace SpaceBattle.Contracts.Identifiers;

/// <summary>
/// Strongly typed unique identifier for a battle session.
/// </summary>
[JsonConverter(typeof(SessionIdJsonConverter))]
public readonly record struct SessionId : IComparable<SessionId>
{
    private SessionId(Guid value)
    {
        Value = value;
    }

    public Guid Value { get; }

    [JsonIgnore]
    public bool IsEmpty => Value == Guid.Empty;

    public static SessionId New()
    {
        return new SessionId(Guid.NewGuid());
    }

    public static SessionId From(Guid value)
    {
        if (value == Guid.Empty)
        {
            throw new ArgumentException("SessionId cannot be empty.", nameof(value));
        }

        return new SessionId(value);
    }

    public static SessionId Parse(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        return From(Guid.Parse(value, CultureInfo.InvariantCulture));
    }

    public int CompareTo(SessionId other)
    {
        return Value.CompareTo(other.Value);
    }

    public static bool operator <(SessionId left, SessionId right)
    {
        return left.CompareTo(right) < 0;
    }

    public static bool operator <=(SessionId left, SessionId right)
    {
        return left.CompareTo(right) <= 0;
    }

    public static bool operator >(SessionId left, SessionId right)
    {
        return left.CompareTo(right) > 0;
    }

    public static bool operator >=(SessionId left, SessionId right)
    {
        return left.CompareTo(right) >= 0;
    }

    public override string ToString()
    {
        return Value.ToString("D", CultureInfo.InvariantCulture);
    }
}
