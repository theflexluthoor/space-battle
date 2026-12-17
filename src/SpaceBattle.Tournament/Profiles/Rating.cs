using System.Globalization;
using System.Text.Json.Serialization;

using SpaceBattle.Contracts.Results;

namespace SpaceBattle.Tournament.Profiles;

/// <summary>
/// Value object representing a player's tournament rating with strict lower bound <c>Value &gt;= 100</c>.
/// </summary>
[JsonConverter(typeof(RatingJsonConverter))]
public readonly record struct Rating : IComparable<Rating>
{
    public const int MinimumValue = 100;

    public const int DefaultInitialValue = 1000;

    private Rating(int value)
    {
        Value = value;
    }

    public static Rating DefaultInitial => new(DefaultInitialValue);

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int Value { get; }

    [JsonIgnore]
    public bool IsInitialized => Value >= MinimumValue;

    public static DomainResult<Rating> Create(int value)
    {
        if (value < MinimumValue)
        {
            return DomainResult.Failure<Rating>(
                "Rating.BelowMinimum",
                $"Rating cannot be lower than {MinimumValue}.");
        }

        return DomainResult.Success(new Rating(value));
    }

    public static Rating CreateClamped(int value)
    {
        return new Rating(Math.Max(MinimumValue, value));
    }

    public Rating ApplyDelta(int delta)
    {
        if (!IsInitialized)
        {
            throw new InvalidOperationException("Cannot apply a delta to an uninitialized Rating.");
        }

        long updated = (long)Value + delta;
        if (updated < MinimumValue)
        {
            return new Rating(MinimumValue);
        }

        if (updated > int.MaxValue)
        {
            return new Rating(int.MaxValue);
        }

        return new Rating((int)updated);
    }

    public int CompareTo(Rating other)
    {
        return Value.CompareTo(other.Value);
    }

    public static bool operator <(Rating left, Rating right)
    {
        return left.CompareTo(right) < 0;
    }

    public static bool operator <=(Rating left, Rating right)
    {
        return left.CompareTo(right) <= 0;
    }

    public static bool operator >(Rating left, Rating right)
    {
        return left.CompareTo(right) > 0;
    }

    public static bool operator >=(Rating left, Rating right)
    {
        return left.CompareTo(right) >= 0;
    }

    public override string ToString()
    {
        return Value.ToString(CultureInfo.InvariantCulture);
    }
}
