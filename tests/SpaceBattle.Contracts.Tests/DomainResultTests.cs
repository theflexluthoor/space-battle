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

        string matched = result.Match(
            onSuccess: static () => "ok",
            onFailure: static error => error.Code);

        Assert.Equal("Fuel.Insufficient", matched);
    }

    [Fact]
    public void GenericSuccess_ShouldExposeValueAndSupportMapAndBind()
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
    }

    [Fact]
    public void GenericFailure_ShouldThrowOnValueAccessAndShortCircuitMapAndBind()
    {
        DomainError expectedError = new("Ammo.Empty", "Ammo bay is empty.");
        DomainResult<int> failed = DomainResult.Failure<int>(expectedError);
        bool mapperCalled = false;

        Assert.False(failed.TryGetValue(out _));
        Assert.Throws<InvalidOperationException>(() => _ = failed.Value);

        DomainResult<string> mapped = failed.Map(v =>
        {
            mapperCalled = true;
            return v.ToString(System.Globalization.CultureInfo.InvariantCulture);
        });

        Assert.False(mapperCalled);
        Assert.True(mapped.IsFailure);
        Assert.Equal(expectedError, mapped.Error);
    }

    [Fact]
    public void DomainError_WithBlankCodeOrMessage_ShouldThrowArgumentException()
    {
        Assert.Throws<ArgumentException>(() => new DomainError("   ", "Message"));
        Assert.Throws<ArgumentException>(() => new DomainError("Code", "   "));
    }
}
