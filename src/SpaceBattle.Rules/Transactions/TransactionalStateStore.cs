using System.Diagnostics.CodeAnalysis;

using SpaceBattle.Contracts.Results;

namespace SpaceBattle.Rules.Transactions;

/// <summary>
/// Single-threaded in-memory state store implementing a local transaction journal (Begin/Commit/Rollback/Compact, PRAC04).
/// Encapsulates rollback semantics behind <see cref="TryGetValue"/> and <see cref="SetValue"/> so failing macro-operations
/// leave rule state completely consistent without compensating actions.
/// </summary>
/// <typeparam name="TValue">Type of state values tracked by the store.</typeparam>
public sealed class TransactionalStateStore<TValue>
{
    private readonly Dictionary<RuleStateKey, TValue> _mainTable = [];
    private readonly Dictionary<RuleStateKey, JournalEntry> _journal = [];
    private readonly Dictionary<Guid, TransactionStatus> _transactions = [];
    private Guid? _activeTransactionId;

    public bool HasActiveTransaction => _activeTransactionId.HasValue;

    public Guid? ActiveTransactionId => _activeTransactionId;

    public int JournalCount => _journal.Count;

    public int TrackedTransactionCount => _transactions.Count;

    public DomainResult<Guid> BeginTransaction()
    {
        if (_activeTransactionId.HasValue)
        {
            return DomainResult.Failure<Guid>(
                "Transaction.AlreadyActive",
                $"Transaction '{_activeTransactionId.Value}' is already in progress.");
        }

        Guid transactionId = Guid.NewGuid();
        _transactions.Add(transactionId, TransactionStatus.InProgress);
        _activeTransactionId = transactionId;

        return DomainResult.Success(transactionId);
    }

    public DomainResult CommitTransaction(Guid transactionId)
    {
        if (_activeTransactionId != transactionId)
        {
            return DomainResult.Failure(
                "Transaction.NotActive",
                $"Transaction '{transactionId}' is not the currently active transaction.");
        }

        _transactions[transactionId] = TransactionStatus.Committed;
        _activeTransactionId = null;
        return DomainResult.Success();
    }

    public DomainResult RollbackTransaction(Guid transactionId)
    {
        if (_activeTransactionId != transactionId)
        {
            return DomainResult.Failure(
                "Transaction.NotActive",
                $"Transaction '{transactionId}' is not the currently active transaction.");
        }

        _transactions[transactionId] = TransactionStatus.RolledBack;
        _activeTransactionId = null;
        return DomainResult.Success();
    }

    public TransactionStatus? GetTransactionStatus(Guid transactionId)
    {
        return _transactions.TryGetValue(transactionId, out TransactionStatus status)
            ? status
            : null;
    }

    public bool TryGetValue(RuleStateKey key, [MaybeNullWhen(false)] out TValue value)
    {
        if (_journal.TryGetValue(key, out JournalEntry entry))
        {
            TransactionStatus status = _transactions[entry.TransactionId];
            if (status is TransactionStatus.Committed or TransactionStatus.InProgress)
            {
                value = entry.Value;
                return true;
            }
        }

        return _mainTable.TryGetValue(key, out value);
    }

    public DomainResult SetValue(RuleStateKey key, TValue value)
    {
        if (key.IsEmpty)
        {
            return DomainResult.Failure("Transaction.EmptyKey", "RuleStateKey cannot be empty.");
        }

        if (_activeTransactionId is { } transactionId)
        {
            if (_journal.TryGetValue(key, out JournalEntry existing)
                && _transactions[existing.TransactionId] == TransactionStatus.Committed)
            {
                _mainTable[key] = existing.Value;
            }

            _journal[key] = new JournalEntry(transactionId, value);
            return DomainResult.Success();
        }

        _ = _journal.Remove(key);
        _mainTable[key] = value;
        return DomainResult.Success();
    }

    public DomainResult Compact()
    {
        if (_activeTransactionId.HasValue)
        {
            return DomainResult.Failure(
                "Transaction.CannotCompactWhileActive",
                "Cannot compact the transaction journal while a transaction is in progress.");
        }

        foreach (KeyValuePair<RuleStateKey, JournalEntry> pair in _journal)
        {
            if (_transactions[pair.Value.TransactionId] == TransactionStatus.Committed)
            {
                _mainTable[pair.Key] = pair.Value.Value;
            }
        }

        _journal.Clear();
        _transactions.Clear();
        return DomainResult.Success();
    }

    public DomainResult ExecuteAtomic(Func<DomainResult> operation)
    {
        ArgumentNullException.ThrowIfNull(operation);

        DomainResult<Guid> began = BeginTransaction();
        if (began.IsFailure)
        {
            return began;
        }

        Guid transactionId = began.Value;
        try
        {
            DomainResult result = operation();
            if (result.IsSuccess)
            {
                DomainResult commitResult = CommitTransaction(transactionId);
                return commitResult.IsFailure ? commitResult : result;
            }

            DomainResult rollbackResult = RollbackTransaction(transactionId);
            return rollbackResult.IsFailure ? rollbackResult : result;
        }
        catch (Exception ex)
        {
            DomainResult rollbackResult = RollbackTransaction(transactionId);
            if (rollbackResult.IsFailure)
            {
                throw new InvalidOperationException(
                    $"Transaction '{transactionId}' failed to roll back after an exception: {rollbackResult.Error.Code} – {rollbackResult.Error.Message}",
                    ex);
            }

            throw;
        }
    }

    private readonly record struct JournalEntry(Guid TransactionId, TValue Value);
}
