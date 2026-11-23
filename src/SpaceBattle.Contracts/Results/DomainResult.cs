using System.Diagnostics.CodeAnalysis;

namespace SpaceBattle.Contracts.Results;

/// <summary>
/// Represents the outcome of a domain operation without using exceptions for expected business failures.
/// </summary>
public class DomainResult
{
    private static readonly DomainResult SuccessSingleton = new(isSuccess: true, error: null);

    protected DomainResult(bool isSuccess, DomainError? error)
    {
        if (isSuccess && error is not null)
        {
            throw new ArgumentException("A successful result cannot contain an error.", nameof(error));
        }

        if (!isSuccess && error is null)
        {
            throw new ArgumentException("A failed result must contain an error.", nameof(error));
        }

        IsSuccess = isSuccess;
        Error = error;
    }

    [MemberNotNullWhen(false, nameof(Error))]
    public bool IsSuccess { get; }

    [MemberNotNullWhen(true, nameof(Error))]
    public bool IsFailure => !IsSuccess;

    public DomainError? Error { get; }

    public static DomainResult Success()
    {
        return SuccessSingleton;
    }

    public static DomainResult Failure(DomainError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return new DomainResult(isSuccess: false, error: error);
    }

    public static DomainResult Failure(string code, string message)
    {
        return Failure(new DomainError(code, message));
    }

    public static DomainResult<TValue> Success<TValue>(TValue value)
    {
        return new DomainResult<TValue>(value);
    }

    public static DomainResult<TValue> Failure<TValue>(DomainError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return new DomainResult<TValue>(error);
    }

    public static DomainResult<TValue> Failure<TValue>(string code, string message)
    {
        return Failure<TValue>(new DomainError(code, message));
    }

    public TOutput Match<TOutput>(Func<TOutput> onSuccess, Func<DomainError, TOutput> onFailure)
    {
        ArgumentNullException.ThrowIfNull(onSuccess);
        ArgumentNullException.ThrowIfNull(onFailure);

        return IsSuccess ? onSuccess() : onFailure(Error);
    }
}
