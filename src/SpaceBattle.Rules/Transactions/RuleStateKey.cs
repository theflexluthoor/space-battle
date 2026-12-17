using System.Text.Json.Serialization;

using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.Rules.Transactions;

/// <summary>
/// Strongly typed composite key identifying a transactional rule property belonging to a specific ship.
/// </summary>
[JsonConverter(typeof(RuleStateKeyJsonConverter))]
public readonly record struct RuleStateKey : IComparable<RuleStateKey>
{
    private readonly string? _propertyName;

    private RuleStateKey(ShipId shipId, string propertyName)
    {
        ShipId = shipId;
        _propertyName = propertyName;
    }

    public ShipId ShipId { get; }

    public string PropertyName => _propertyName ?? string.Empty;

    [JsonIgnore]
    public bool IsEmpty => ShipId.IsEmpty || string.IsNullOrWhiteSpace(_propertyName);

    public static DomainResult<RuleStateKey> Create(ShipId shipId, string propertyName)
    {
        if (shipId.IsEmpty)
        {
            return DomainResult.Failure<RuleStateKey>("RuleStateKey.EmptyShipId", "ShipId cannot be empty.");
        }

        if (string.IsNullOrWhiteSpace(propertyName))
        {
            return DomainResult.Failure<RuleStateKey>(
                "RuleStateKey.EmptyPropertyName",
                "PropertyName cannot be empty.");
        }

        return DomainResult.Success(new RuleStateKey(shipId, propertyName.Trim()));
    }

    public bool Equals(RuleStateKey other)
    {
        return ShipId == other.ShipId
            && string.Equals(PropertyName, other.PropertyName, StringComparison.Ordinal);
    }

    public override int GetHashCode()
    {
        return HashCode.Combine(ShipId, StringComparer.Ordinal.GetHashCode(PropertyName));
    }

    public int CompareTo(RuleStateKey other)
    {
        int shipComparison = ShipId.CompareTo(other.ShipId);
        return shipComparison != 0
            ? shipComparison
            : string.Compare(PropertyName, other.PropertyName, StringComparison.Ordinal);
    }

    public static bool operator <(RuleStateKey left, RuleStateKey right)
    {
        return left.CompareTo(right) < 0;
    }

    public static bool operator <=(RuleStateKey left, RuleStateKey right)
    {
        return left.CompareTo(right) <= 0;
    }

    public static bool operator >(RuleStateKey left, RuleStateKey right)
    {
        return left.CompareTo(right) > 0;
    }

    public static bool operator >=(RuleStateKey left, RuleStateKey right)
    {
        return left.CompareTo(right) >= 0;
    }

    public override string ToString()
    {
        return $"{ShipId}:{PropertyName}";
    }
}
