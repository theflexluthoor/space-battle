using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;

namespace SpaceBattle.Contracts.Results;

/// <summary>
/// Represents the outcome of a domain operation that returns a value on success.
/// </summary>
/// <typeparam name="TValue">Type of the value produced on success.</typeparam>
public sealed class DomainResult<TValue> : DomainResult, IEquatable<DomainResult<TValue>>
{
    private readonly TValue? _value;

    internal DomainResult(TValue value)
        : base()
    {
        _value = value;
    }

    internal DomainResult(DomainError error)
        : base(error)
    {
        _value = default;
    }

    [JsonIgnore]
    public TValue Value
    {
        get
        {
            if (IsFailure)
            {
                throw new InvalidOperationException($"Cannot access Value of a failed result ({Error}).");
            }

            return _value!;
        }
    }

    public bool TryGetValue([MaybeNullWhen(false)] out TValue value)
    {
        if (IsSuccess)
        {
            value = _value!;
            return true;
        }

        value = default;
        return false;
    }

    public DomainResult<TNext> Map<TNext>(Func<TValue, TNext> mapper)
    {
        ArgumentNullException.ThrowIfNull(mapper);

        return IsSuccess
            ? Success(mapper(_value!))
            : Failure<TNext>(Error);
    }

    public DomainResult<TNext> Bind<TNext>(Func<TValue, DomainResult<TNext>> binder)
    {
        ArgumentNullException.ThrowIfNull(binder);

        return IsSuccess
            ? binder(_value!)
            : Failure<TNext>(Error);
    }

    public TOutput Match<TOutput>(Func<TValue, TOutput> onSuccess, Func<DomainError, TOutput> onFailure)
    {
        ArgumentNullException.ThrowIfNull(onSuccess);
        ArgumentNullException.ThrowIfNull(onFailure);

        return IsSuccess ? onSuccess(_value!) : onFailure(Error);
    }

    public bool Equals(DomainResult<TValue>? other)
    {
        if (other is null || IsSuccess != other.IsSuccess)
        {
            return false;
        }

        return IsSuccess
            ? EqualityComparer<TValue>.Default.Equals(_value, other._value)
            : Error.Equals(other.Error);
    }

    public override bool Equals(DomainResult? other)
    {
        return other is DomainResult<TValue> typed && Equals(typed);
    }

    public override bool Equals(object? obj)
    {
        return Equals(obj as DomainResult<TValue>);
    }

    public override int GetHashCode()
    {
        return IsSuccess
            ? HashCode.Combine(typeof(DomainResult<TValue>), true, _value)
            : HashCode.Combine(typeof(DomainResult<TValue>), false, Error);
    }
}
