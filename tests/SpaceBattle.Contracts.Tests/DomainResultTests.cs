using System.Globalization;
using System.Text.Json;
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
    public void StructuralEquality_ShouldHoldForDomainResultAndGenericDomainResult()
    {
        DomainResult ok1 = DomainResult.Success();
        DomainResult ok2 = DomainResult.Success();
        DomainResult fail1 = DomainResult.Failure("E.1", "Message");
        DomainResult fail1Copy = DomainResult.Failure("E.1", "Message");
        DomainResult fail2 = DomainResult.Failure("E.2", "Other");

        Assert.True(ok1.Equals(ok2));
        Assert.True(ok1.Equals((object)ok2));
        Assert.Equal(ok1.GetHashCode(), ok2.GetHashCode());
        Assert.True(fail1.Equals(fail1Copy));
        Assert.Equal(fail1.GetHashCode(), fail1Copy.GetHashCode());
        Assert.False(ok1.Equals(fail1));
        Assert.False(fail1.Equals(fail2));
        Assert.False(ok1.Equals(null));
        Assert.False(ok1.Equals((object?)"not-a-result"));

        DomainResult<int> gOk1 = DomainResult.Success(42);
        DomainResult<int> gOk1Copy = DomainResult.Success(42);
        DomainResult<int> gOk2 = DomainResult.Success(99);
        DomainResult<int> gFail1 = DomainResult.Failure<int>("E.1", "Message");
        DomainResult<int> gFail1Copy = DomainResult.Failure<int>("E.1", "Message");
        DomainResult<int> gFail2 = DomainResult.Failure<int>("E.2", "Other");

        Assert.True(gOk1.Equals(gOk1Copy));
        Assert.True(gOk1.Equals((DomainResult)gOk1Copy));
        Assert.True(gOk1.Equals((object)gOk1Copy));
        Assert.Equal(gOk1.GetHashCode(), gOk1Copy.GetHashCode());
        Assert.False(gOk1.Equals(gOk2));
        Assert.False(gOk1.Equals(gFail1));
        Assert.False(gOk1.Equals((DomainResult<int>?)null));

        Assert.True(gFail1.Equals(gFail1Copy));
        Assert.Equal(gFail1.GetHashCode(), gFail1Copy.GetHashCode());
        Assert.False(gFail1.Equals(gFail2));

        Assert.False(ok1.Equals(gOk1));
        Assert.False(gOk1.Equals(ok1));
        Assert.False(fail1.Equals(gFail1));
        Assert.False(gFail1.Equals(fail1));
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

        DomainResult<int> boundFailure = initial.Bind(static _ => DomainResult.Failure<int>("Step.Failed", "Rejected."));
        Assert.True(boundFailure.IsFailure);
        Assert.Equal("Step.Failed", boundFailure.Error.Code);

        string matched = chained.Match(
            onSuccess: static v => v.ToString(CultureInfo.InvariantCulture),
            onFailure: static error => error.Code);

        Assert.Equal("25", matched);
    }

    [Fact]
    public void GenericFailure_ShouldThrowOnValueAccessShortCircuitOperationsAndSerializeSafely()
    {
        DomainResult<int> failed = DomainResult.Failure<int>("Ammo.Empty", "Ammo bay is empty.");
        bool callbackCalled = false;

        Assert.False(failed.TryGetValue(out int outValue));
        Assert.Equal(0, outValue);
        Assert.Throws<InvalidOperationException>(() => _ = failed.Value);

        string json = JsonSerializer.Serialize(failed);
        Assert.Contains("\"IsFailure\":true", json, StringComparison.Ordinal);
        Assert.Contains("\"Ammo.Empty\"", json, StringComparison.Ordinal);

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
    public void NullGuards_ShouldThrowArgumentNullException()
    {
        DomainResult success = DomainResult.Success();
        DomainResult<int> genericSuccess = DomainResult.Success(1);

        Assert.Throws<ArgumentNullException>(() => DomainResult.Failure((DomainError)null!));
        Assert.Throws<ArgumentNullException>(() => DomainResult.Failure<int>((DomainError)null!));
        Assert.Throws<ArgumentNullException>(() => new DomainError(null!, "Message"));
        Assert.Throws<ArgumentNullException>(() => new DomainError("Code", null!));

        Assert.Throws<ArgumentNullException>(() => success.Match<int>(null!, static _ => 0));
        Assert.Throws<ArgumentNullException>(() => success.Match(static () => 1, null!));
        Assert.Throws<ArgumentNullException>(() => genericSuccess.Map<int>(null!));
        Assert.Throws<ArgumentNullException>(() => genericSuccess.Bind<int>(null!));
        Assert.Throws<ArgumentNullException>(() => genericSuccess.Match<int>(null!, static _ => 0));
        Assert.Throws<ArgumentNullException>(() => genericSuccess.Match(static v => v, null!));
    }

    [Fact]
    public void DomainError_ShouldTrimFieldsAndRejectBlankValues()
    {
        DomainError error = new("  Fuel.Low  ", "  Not enough fuel.  ");

        Assert.Equal("Fuel.Low", error.Code);
        Assert.Equal("Not enough fuel.", error.Message);

        Assert.Throws<ArgumentException>(() => new DomainError("   ", "Message"));
        Assert.Throws<ArgumentException>(() => new DomainError("Code", "   "));
    }
}
