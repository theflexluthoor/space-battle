using System.Globalization;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.Contracts.Tests;

public sealed class DomainResultTests
{
    [Fact]
    public void Success_ShouldHaveNoErrorAndInvokeSuccessBranch()
    {
        DomainResult result = DomainResult.Success();

        Assert.True(result.IsSuccess);
        Assert.False(result.IsFailure);
        Assert.Null(result.Error);

        string matched = result.Match(
            onSuccess: static () => "ok",
            onFailure: static error => error.Code);

        Assert.Equal("ok", matched);
    }

    [Fact]
    public void Failure_ShouldContainErrorAndInvokeFailureBranch()
    {
        DomainResult result = DomainResult.Failure("Fuel.Insufficient", "Not enough fuel for maneuver.");

        Assert.False(result.IsSuccess);
        Assert.True(result.IsFailure);
        Assert.NotNull(result.Error);
        Assert.Equal("Fuel.Insufficient", result.Error.Code);
        Assert.Equal("Not enough fuel for maneuver.", result.Error.Message);
        Assert.Equal("Fuel.Insufficient: Not enough fuel for maneuver.", result.Error.ToString());

        string matched = result.Match(
            onSuccess: static () => "ok",
            onFailure: static error => error.Code);

        Assert.Equal("Fuel.Insufficient", matched);
    }

    [Fact]
    public void ProtectedConstructor_WithInconsistentState_ShouldThrowArgumentException()
    {
        DomainError error = new("Domain.Invalid", "Invalid state.");

        Assert.Throws<ArgumentException>(() => new TestableDomainResult(isSuccess: true, error: error));
        Assert.Throws<ArgumentException>(() => new TestableDomainResult(isSuccess: false, error: null));
    }

    [Fact]
    public void GenericSuccess_ShouldExposeValueAndSupportMapBindAndMatch()
    {
        DomainResult<int> initial = DomainResult.Success(10);

        Assert.True(initial.TryGetValue(out int rawValue));
        Assert.Equal(10, rawValue);
        Assert.Equal(10, initial.Value);

        DomainResult<int> chained = initial
            .Map(static v => v * 2)
            .Bind(static v => DomainResult.Success(v + 5));

        Assert.True(chained.IsSuccess);
        Assert.Equal(25, chained.Value);

        string matched = chained.Match(
            onSuccess: static v => v.ToString(CultureInfo.InvariantCulture),
            onFailure: static error => error.Code);

        Assert.Equal("25", matched);
    }

    [Fact]
    public void GenericFailure_ShouldThrowOnValueAccessAndShortCircuitMapBindAndMatch()
    {
        DomainResult<int> failed = DomainResult.Failure<int>("Ammo.Empty", "Ammo bay is empty.");
        bool callbackCalled = false;

        Assert.False(failed.TryGetValue(out _));
        Assert.Throws<InvalidOperationException>(() => _ = failed.Value);

        DomainResult<string> mapped = failed.Map(v =>
        {
            callbackCalled = true;
            return v.ToString(CultureInfo.InvariantCulture);
        });

        DomainResult<string> bound = failed.Bind(v =>
        {
            callbackCalled = true;
            return DomainResult.Success(v.ToString(CultureInfo.InvariantCulture));
        });

        string matched = failed.Match(
            onSuccess: v =>
            {
                callbackCalled = true;
                return v.ToString(CultureInfo.InvariantCulture);
            },
            onFailure: static error => error.Code);

        Assert.False(callbackCalled);
        Assert.True(mapped.IsFailure);
        Assert.True(bound.IsFailure);
        Assert.Equal("Ammo.Empty", mapped.Error.Code);
        Assert.Equal("Ammo.Empty", bound.Error.Code);
        Assert.Equal("Ammo.Empty", matched);
    }

    [Fact]
    public void DomainError_WithBlankCodeOrMessage_ShouldThrowArgumentException()
    {
        Assert.Throws<ArgumentException>(() => new DomainError("   ", "Message"));
        Assert.Throws<ArgumentException>(() => new DomainError("Code", "   "));
    }

    private sealed class TestableDomainResult(bool isSuccess, DomainError? error)
        : DomainResult(isSuccess, error);
}
