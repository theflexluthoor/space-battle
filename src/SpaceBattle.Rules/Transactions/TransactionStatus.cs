namespace SpaceBattle.Rules.Transactions;

/// <summary>
/// Lifecycle status of an in-memory transaction journal entry (PRAC04).
/// </summary>
public enum TransactionStatus
{
    InProgress = 0,
    Committed = 1,
    RolledBack = 2,
}
