using System.Diagnostics.CodeAnalysis;

namespace SpaceBattle.Contracts.Results;

/// <summary>
/// Represents the outcome of a domain operation without using exceptions for expected business failures.
/// </summary>
public class DomainResult : IEquatable<DomainResult>
{
    private static readonly DomainResult CachedSuccess = new();

    private protected DomainResult()
    {
        IsSuccess = true;
        Error = null;
    }

    private protected DomainResult(DomainError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        IsSuccess = false;
        Error = error;
    }

    [MemberNotNullWhen(false, nameof(Error))]
    public bool IsSuccess { get; }

    [MemberNotNullWhen(true, nameof(Error))]
    public bool IsFailure => !IsSuccess;

    public DomainError? Error { get; }

    public static DomainResult Success()
    {
        return CachedSuccess;
    }

    public static DomainResult Failure(DomainError error)
    {
        return new DomainResult(error);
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

    public virtual bool Equals(DomainResult? other)
    {
        if (other is null || other.GetType() != GetType())
        {
            return false;
        }

        return IsSuccess == other.IsSuccess && EqualityComparer<DomainError>.Default.Equals(Error, other.Error);
    }

    public override bool Equals(object? obj)
    {
        return Equals(obj as DomainResult);
    }

    public override int GetHashCode()
    {
        return HashCode.Combine(GetType(), IsSuccess, Error);
    }
}
