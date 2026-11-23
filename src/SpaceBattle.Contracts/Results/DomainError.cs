namespace SpaceBattle.Contracts.Results;

/// <summary>
/// Immutable descriptor of a domain rule violation or expected business rejection.
/// </summary>
public sealed record DomainError
{
    public DomainError(string code, string message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);

        Code = code.Trim();
        Message = message.Trim();
    }

    public string Code { get; }

    public string Message { get; }

    public override string ToString()
    {
        return $"{Code}: {Message}";
    }
}
