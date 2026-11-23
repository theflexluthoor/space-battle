using System.Diagnostics.CodeAnalysis;

namespace SpaceBattle.Contracts.Results;

/// <summary>
/// Represents the outcome of a domain operation that returns a value on success.
/// </summary>
/// <typeparam name="TValue">Type of the value produced on success.</typeparam>
public sealed class DomainResult<TValue> : DomainResult
{
    private readonly TValue? _value;

    internal DomainResult(TValue value)
        : base(isSuccess: true, error: null)
    {
        _value = value;
    }

    internal DomainResult(DomainError error)
        : base(isSuccess: false, error: error)
    {
        _value = default;
    }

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
}
