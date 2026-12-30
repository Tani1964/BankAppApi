using System.ComponentModel.DataAnnotations;
using BankApp.Domain;

namespace BankApp.Api.Contracts;

/// <summary>Positive, within limits, and with no more than two decimal places.</summary>
[AttributeUsage(AttributeTargets.Parameter | AttributeTargets.Property)]
public class MoneyAmountAttribute() : ValidationAttribute(
    $"{{0}} must be more than 0, at most 1,000,000,000, and have no more than 2 decimal places.")
{
    public override bool IsValid(object? value) => value is null || (value is decimal amount && Money.IsValidAmount(amount));
}

// Enums and amounts are nullable and [Required] so that leaving one out is an error,
// not a silent "Savings", "NGN" or 0.
public record OpenAccountRequest(
    [StringLength(100, MinimumLength = 1)] string Name,
    [Required] AccountType? Type,
    [Required] Currency? Currency);

public record DepositRequest(
    [StringLength(20)] string AccountNumber,
    [Required, MoneyAmount] decimal? Amount,
    [Required] Currency? Currency,
    [StringLength(200)] string? Description = null);

public record WithdrawalRequest(
    [Required] Guid? AccountId,
    [Required, MoneyAmount] decimal? Amount,
    [Required] Currency? Currency,
    [StringLength(6)] string Pin,
    [StringLength(200)] string? Description = null);

public record TransferRequest(
    [Required] Guid? SourceAccountId,
    [StringLength(20)] string DestinationAccountNumber,
    [Required, MoneyAmount] decimal? Amount,
    [Required] Currency? Currency,
    [StringLength(6)] string Pin,
    [StringLength(200)] string? Description = null);

public record ReasonRequest([StringLength(200, MinimumLength = 5)] string Reason);

public record AccountResponse(
    Guid Id, string Number, string Name, AccountType Type, Currency Currency,
    decimal Balance, AccountStatus Status, DateTimeOffset CreatedAt, DateTimeOffset? ClosedAt);

/// <param name="From">The account debited. Other people's account numbers are masked.</param>
/// <param name="To">The account credited. Other people's account numbers are masked.</param>
/// <param name="Accounts">The effect on the accounts you are allowed to see.</param>
public record ReceiptResponse(
    string Reference, TransactionType Type, TransactionStatus Status, decimal Amount, Currency Currency,
    string? Description, DateTimeOffset CreatedAt, string From, string To,
    string? Reverses, string? ReversedBy, IReadOnlyList<ReceiptEntry> Accounts);

public record ReceiptEntry(Guid AccountId, string AccountNumber, EntryDirection Direction, decimal BalanceAfter);

public record HistoryItem(
    string Reference, TransactionType Type, TransactionStatus Status, EntryDirection Direction, decimal Amount,
    Currency Currency, decimal BalanceAfter, string Counterparty, string? Description, DateTimeOffset CreatedAt);

public enum HistorySort
{
    Newest,
    Oldest,
    Largest,
    Smallest
}

public class PageQuery
{
    [Range(1, 100_000)] public int Page { get; init; } = 1;
    [Range(1, 100)] public int PageSize { get; init; } = 20;
}

public class HistoryQuery : PageQuery
{
    public TransactionType? Type { get; init; }
    public EntryDirection? Direction { get; init; }
    public TransactionStatus? Status { get; init; }
    public DateTimeOffset? From { get; init; }
    public DateTimeOffset? To { get; init; }
    [Range(0, 1_000_000_000)] public decimal? MinAmount { get; init; }
    [Range(0, 1_000_000_000)] public decimal? MaxAmount { get; init; }

    /// <summary>Matches part of the reference or description.</summary>
    [StringLength(100)] public string? Search { get; init; }
    public HistorySort Sort { get; init; }
}

public class AccountSearchQuery : PageQuery
{
    [StringLength(20)] public string? Number { get; init; }
    public AccountStatus? Status { get; init; }
}

public record PagedResponse<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount)
{
    public int TotalPages => (int)Math.Ceiling(TotalCount / (double)PageSize);
}

public record AuditEventResponse(
    long Id, Guid? ActorId, string Action, string SubjectId, string? Reason, DateTimeOffset CreatedAt);

/// <param name="IsBalanced">True when every check below found nothing wrong.</param>
public record ReconciliationReport(
    bool IsBalanced, DateTimeOffset CheckedAt, int AccountsChecked, int TransactionsChecked,
    IReadOnlyList<CurrencyTotal> Totals, IReadOnlyList<BalanceMismatch> BalanceMismatches,
    IReadOnlyList<string> UnbalancedTransactions);

public record CurrencyTotal(Currency Currency, decimal Debits, decimal Credits, decimal CustomerBalances, decimal SimulatedCash);

public record BalanceMismatch(Guid AccountId, decimal StoredBalance, decimal LedgerBalance);
