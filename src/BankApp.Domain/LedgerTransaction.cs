namespace BankApp.Domain;

public enum TransactionType
{
    Deposit,
    Withdrawal,
    Transfer,
    Reversal
}

/// <summary>Worked out from the ledger, never stored: a transaction is reversed when a reversal points at it.</summary>
public enum TransactionStatus
{
    Completed,
    Reversed
}

public enum EntryDirection
{
    Debit,
    Credit
}

/// <summary>One side of a transaction. Never changed or deleted once written.</summary>
public class LedgerEntry
{
    private LedgerEntry()
    {
    }

    public long Id { get; private init; }
    public Guid TransactionId { get; private init; }
    public Guid AccountId { get; private init; }
    public Account Account { get; private init; } = null!;
    public EntryDirection Direction { get; private init; }
    public decimal Amount { get; private init; }

    /// <summary>The customer's balance after this entry. Null for system accounts.</summary>
    public decimal? BalanceAfter { get; private init; }

    internal static LedgerEntry Post(Guid transactionId, Account account, EntryDirection direction, decimal amount) => new()
    {
        TransactionId = transactionId,
        AccountId = account.Id,
        Account = account,
        Direction = direction,
        Amount = amount,
        BalanceAfter = account.Apply(direction, amount)
    };
}

/// <summary>
/// A double-entry transaction: one debit and one credit of the same amount. Creating one is the
/// only way to change an account's balance, so money cannot appear or vanish without a record.
/// </summary>
public class LedgerTransaction
{
    private readonly List<LedgerEntry> _entries = [];

    private LedgerTransaction()
    {
    }

    public Guid Id { get; private init; }
    public required string Reference { get; init; }
    public TransactionType Type { get; private init; }
    public decimal Amount { get; private init; }
    public Currency Currency { get; private init; }
    public string? Description { get; private init; }
    public Guid InitiatedBy { get; private init; }
    public DateTimeOffset CreatedAt { get; private init; }

    /// <summary>For a reversal, the transaction it undoes.</summary>
    public Guid? ReversesId { get; private init; }

    public IReadOnlyList<LedgerEntry> Entries => _entries;

    public static LedgerTransaction Transfer(
        Account source, Account destination, decimal amount, Currency currency, string? description, PostingContext context)
    {
        if (source.Id == destination.Id)
        {
            throw new BusinessRuleException(ErrorCode.SameAccount, "Choose a different account to send money to.");
        }

        source.EnsureActive();
        if (destination.Kind != AccountKind.Customer || destination.Status != AccountStatus.Active)
        {
            throw DestinationUnavailable();
        }

        return Create(TransactionType.Transfer, source, destination, amount, currency, description, context);
    }

    public static LedgerTransaction Deposit(
        Account cash, Account account, decimal amount, Currency currency, string? description, PostingContext context)
    {
        account.EnsureActive();
        return Create(TransactionType.Deposit, cash, account, amount, currency, description, context);
    }

    public static LedgerTransaction Withdrawal(
        Account account, Account cash, decimal amount, Currency currency, string? description, PostingContext context)
    {
        account.EnsureActive();
        return Create(TransactionType.Withdrawal, account, cash, amount, currency, description, context);
    }

    /// <summary>
    /// Undoes a transaction by posting its mirror image; the original stays as it was.
    /// Frozen accounts are allowed, because freezing and then reversing is how fraud is put right.
    /// </summary>
    /// <param name="debited">The account the original debited: it gets its money back.</param>
    /// <param name="credited">The account the original credited: it pays the money back.</param>
    public static LedgerTransaction Reverse(
        LedgerTransaction original, Account debited, Account credited, string reason, PostingContext context)
    {
        if (original.Type == TransactionType.Reversal)
        {
            throw new BusinessRuleException(ErrorCode.NotReversible, "A reversal cannot itself be reversed.");
        }

        if (debited.Status == AccountStatus.Closed || credited.Status == AccountStatus.Closed)
        {
            throw new BusinessRuleException(ErrorCode.AccountNotActive, "One of the accounts has been closed.");
        }

        return Create(TransactionType.Reversal, credited, debited, original.Amount, original.Currency, reason, context, original.Id);
    }

    public static BusinessRuleException DestinationUnavailable() =>
        new(ErrorCode.DestinationUnavailable, "The destination account cannot receive this payment.");

    private static LedgerTransaction Create(
        TransactionType type, Account debit, Account credit, decimal amount, Currency currency,
        string? description, PostingContext context, Guid? reversesId = null)
    {
        Money.EnsureValidAmount(amount);
        if (debit.Currency != currency || credit.Currency != currency)
        {
            throw new BusinessRuleException(ErrorCode.CurrencyMismatch, $"Both accounts must be in {currency}.");
        }

        var transaction = new LedgerTransaction
        {
            Id = context.TransactionId,
            Reference = context.Reference,
            Type = type,
            Amount = amount,
            Currency = currency,
            Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
            InitiatedBy = context.InitiatedBy,
            CreatedAt = context.Now,
            ReversesId = reversesId
        };

        // Debit first: it is the side that can fail for lack of funds.
        transaction._entries.Add(LedgerEntry.Post(transaction.Id, debit, EntryDirection.Debit, amount));
        transaction._entries.Add(LedgerEntry.Post(transaction.Id, credit, EntryDirection.Credit, amount));
        return transaction;
    }
}

/// <summary>Who is posting, when, and under which id and reference.</summary>
public record PostingContext(Guid TransactionId, string Reference, Guid InitiatedBy, DateTimeOffset Now);
