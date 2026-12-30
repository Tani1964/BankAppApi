namespace BankApp.Domain;

/// <summary>Customer accounts hold customers' money. System accounts are the bank's side of each posting.</summary>
public enum AccountKind
{
    Customer,
    System
}

public enum AccountType
{
    Savings,
    Current
}

public enum AccountStatus
{
    Active,
    Frozen,
    Closed
}

public class Account
{
    public const int MaxOpenAccountsPerCustomer = 10;

    private Account()
    {
    }

    public Guid Id { get; private init; }
    public required string Number { get; init; }
    public required string Name { get; init; }
    public AccountKind Kind { get; private init; }
    public AccountType? Type { get; private init; }
    public Currency Currency { get; private init; }
    public AccountStatus Status { get; private set; }

    /// <summary>
    /// A running total of the account's ledger entries, kept so that checking funds is one row read.
    /// Only <see cref="LedgerTransaction"/> can change it. System accounts always show 0: their
    /// position is worked out from the ledger, so that postings don't all queue for one row.
    /// </summary>
    public decimal Balance { get; private set; }

    public Guid? OwnerId { get; private init; }
    public DateTimeOffset CreatedAt { get; private init; }
    public DateTimeOffset? ClosedAt { get; private set; }

    /// <summary>PostgreSQL's xmin: a write based on a stale read fails instead of overwriting.</summary>
    public uint Version { get; private set; }

    public static Account Open(
        Guid ownerId, string number, string name, AccountType type, Currency currency, DateTimeOffset now) => new()
        {
            Id = Guid.CreateVersion7(now),
            OwnerId = ownerId,
            Number = number,
            Name = name.Trim(),
            Kind = AccountKind.Customer,
            Type = type,
            Currency = currency,
            Status = AccountStatus.Active,
            CreatedAt = now
        };

    /// <summary>The bank's simulated cash. Every deposit and withdrawal has its other half here.</summary>
    public static Account SimulatedCash(Guid id, Currency currency, DateTimeOffset createdAt) => new()
    {
        Id = id,
        Number = $"SYS-CASH-{currency}",
        Name = $"Simulated cash ({currency})",
        Kind = AccountKind.System,
        Currency = currency,
        Status = AccountStatus.Active,
        CreatedAt = createdAt
    };

    public void Freeze()
    {
        EnsureCustomerAccount();
        ChangeStatus(AccountStatus.Active, AccountStatus.Frozen);
    }

    public void Unfreeze()
    {
        EnsureCustomerAccount();
        ChangeStatus(AccountStatus.Frozen, AccountStatus.Active);
    }

    public void Close(DateTimeOffset now)
    {
        EnsureCustomerAccount();
        if (Status == AccountStatus.Active && Balance != 0)
        {
            throw new BusinessRuleException(ErrorCode.AccountNotEmpty,
                "Move the remaining balance out before closing the account.");
        }

        ChangeStatus(AccountStatus.Active, AccountStatus.Closed);
        ClosedAt = now;
    }

    internal void EnsureActive()
    {
        if (Status != AccountStatus.Active)
        {
            throw new BusinessRuleException(ErrorCode.AccountNotActive,
                $"The account is {Status.ToString().ToLowerInvariant()}.");
        }
    }

    /// <summary>Applies one ledger entry and returns the new balance (null for system accounts).</summary>
    internal decimal? Apply(EntryDirection direction, decimal amount)
    {
        if (Kind == AccountKind.System) return null;

        // The customer's money is something the bank owes, so a credit increases it.
        var balance = direction == EntryDirection.Credit ? Balance + amount : Balance - amount;
        if (balance < 0)
        {
            throw new BusinessRuleException(ErrorCode.InsufficientFunds, "The account does not have enough money.");
        }

        return Balance = balance;
    }

    private void ChangeStatus(AccountStatus from, AccountStatus to)
    {
        if (Status != from)
        {
            throw new BusinessRuleException(ErrorCode.InvalidStatusChange,
                $"An account that is {Status.ToString().ToLowerInvariant()} cannot become {to.ToString().ToLowerInvariant()}.");
        }

        Status = to;
    }

    private void EnsureCustomerAccount()
    {
        if (Kind != AccountKind.Customer)
        {
            throw new InvalidOperationException("System accounts cannot change status.");
        }
    }
}
