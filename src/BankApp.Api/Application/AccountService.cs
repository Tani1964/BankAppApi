using System.Linq.Expressions;
using BankApp.Api.Contracts;
using BankApp.Api.Infrastructure;
using BankApp.Domain;
using Microsoft.EntityFrameworkCore;

namespace BankApp.Api.Application;

public interface IAccountService
{
    Task<AccountResponse> OpenAsync(Actor actor, OpenAccountRequest request, CancellationToken ct);
    Task<IReadOnlyList<AccountResponse>> ListOwnAsync(Actor actor, CancellationToken ct);
    Task<AccountResponse> GetAsync(Actor actor, Guid accountId, CancellationToken ct);
    Task<PagedResponse<AccountResponse>> SearchAsync(AccountSearchQuery query, CancellationToken ct);
    Task<PagedResponse<HistoryItem>> GetHistoryAsync(Actor actor, Guid accountId, HistoryQuery query, CancellationToken ct);
    Task<AccountResponse> CloseAsync(Actor actor, Guid accountId, CancellationToken ct);
    Task<AccountResponse> FreezeAsync(Actor actor, Guid accountId, string reason, CancellationToken ct);
    Task<AccountResponse> UnfreezeAsync(Actor actor, Guid accountId, string reason, CancellationToken ct);
}

public class AccountService(BankDbContext db, TimeProvider time) : IAccountService
{
    private static readonly Expression<Func<Account, AccountResponse>> ToResponse = a =>
        new AccountResponse(a.Id, a.Number, a.Name, a.Type!.Value, a.Currency, a.Balance, a.Status, a.CreatedAt, a.ClosedAt);

    public async Task<AccountResponse> OpenAsync(Actor actor, OpenAccountRequest request, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        // Locking the user makes simultaneous requests count one after the other.
        await db.LockUserAsync(actor.UserId, ct);
        var open = await db.Accounts.CountAsync(a => a.OwnerId == actor.UserId && a.Status != AccountStatus.Closed, ct);
        if (open >= Account.MaxOpenAccountsPerCustomer)
        {
            throw new BusinessRuleException(ErrorCode.AccountLimitReached,
                $"You can have at most {Account.MaxOpenAccountsPerCustomer} open accounts.");
        }

        var now = time.GetUtcNow();
        var account = Account.Open(
            actor.UserId, await NewNumberAsync(ct), request.Name, request.Type!.Value, request.Currency!.Value, now);
        db.Accounts.Add(account);
        db.Audit(actor.UserId, AuditAction.AccountOpened, account.Id.ToString(), now);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return ToResponse.Compile()(account);
    }

    public async Task<IReadOnlyList<AccountResponse>> ListOwnAsync(Actor actor, CancellationToken ct) =>
        await db.Accounts.Where(a => a.OwnerId == actor.UserId).OrderBy(a => a.Id).Select(ToResponse).ToListAsync(ct);

    public async Task<AccountResponse> GetAsync(Actor actor, Guid accountId, CancellationToken ct) =>
        await VisibleTo(actor).Where(a => a.Id == accountId).Select(ToResponse).SingleOrDefaultAsync(ct) ?? throw NotFound();

    public Task<PagedResponse<AccountResponse>> SearchAsync(AccountSearchQuery query, CancellationToken ct)
    {
        var accounts = db.Accounts.Where(a => a.Kind == AccountKind.Customer);
        if (query.Number != null) accounts = accounts.Where(a => a.Number == query.Number);
        if (query.Status != null) accounts = accounts.Where(a => a.Status == query.Status);
        return accounts.OrderBy(a => a.Id).Select(ToResponse).ToPageAsync(query, ct);
    }

    public async Task<PagedResponse<HistoryItem>> GetHistoryAsync(
        Actor actor, Guid accountId, HistoryQuery query, CancellationToken ct)
    {
        if (!await VisibleTo(actor).AnyAsync(a => a.Id == accountId, ct)) throw NotFound();

        // One SQL query however many rows there are: status and counterparty are subqueries in it.
        var rows =
            from entry in db.Entries
            where entry.AccountId == accountId
            join transaction in db.Transactions on entry.TransactionId equals transaction.Id
            select new
            {
                Entry = entry,
                Transaction = transaction,
                IsReversed = db.Transactions.Any(r => r.ReversesId == transaction.Id),
                Counterparty = db.Entries
                    .Where(other => other.TransactionId == transaction.Id && other.Id != entry.Id)
                    .Select(other => other.Account).First()
            };

        if (query.Type != null) rows = rows.Where(r => r.Transaction.Type == query.Type);
        if (query.Direction != null) rows = rows.Where(r => r.Entry.Direction == query.Direction);
        if (query.Status != null) rows = rows.Where(r => r.IsReversed == (query.Status == TransactionStatus.Reversed));
        if (query.From?.ToUniversalTime() is { } from) rows = rows.Where(r => r.Transaction.CreatedAt >= from);
        if (query.To?.ToUniversalTime() is { } to) rows = rows.Where(r => r.Transaction.CreatedAt < to);
        if (query.MinAmount != null) rows = rows.Where(r => r.Entry.Amount >= query.MinAmount);
        if (query.MaxAmount != null) rows = rows.Where(r => r.Entry.Amount <= query.MaxAmount);
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var pattern = $"%{EscapeLike(query.Search.Trim())}%";
            rows = rows.Where(r => EF.Functions.ILike(r.Transaction.Reference, pattern, @"\")
                || EF.Functions.ILike(r.Transaction.Description!, pattern, @"\"));
        }

        // Entry ids follow the order money moved; they also break ties, so pages never overlap.
        rows = query.Sort switch
        {
            HistorySort.Oldest => rows.OrderBy(r => r.Entry.Id),
            HistorySort.Largest => rows.OrderByDescending(r => r.Entry.Amount).ThenByDescending(r => r.Entry.Id),
            HistorySort.Smallest => rows.OrderBy(r => r.Entry.Amount).ThenByDescending(r => r.Entry.Id),
            _ => rows.OrderByDescending(r => r.Entry.Id)
        };

        var page = await rows.Select(r => new
        {
            r.Transaction.Reference,
            r.Transaction.Type,
            r.IsReversed,
            r.Entry.Direction,
            r.Entry.Amount,
            r.Transaction.Currency,
            r.Entry.BalanceAfter,
            r.Counterparty.Number,
            r.Counterparty.Kind,
            r.Counterparty.OwnerId,
            r.Transaction.Description,
            r.Transaction.CreatedAt
        }).ToPageAsync(query, ct);

        return new(
            [.. page.Items.Select(r => new HistoryItem(
                r.Reference, r.Type, r.IsReversed ? TransactionStatus.Reversed : TransactionStatus.Completed,
                r.Direction, r.Amount, r.Currency, r.BalanceAfter!.Value,
                Display(actor, r.Number, r.Kind, r.OwnerId), r.Description, r.CreatedAt))],
            page.Page, page.PageSize, page.TotalCount);
    }

    public Task<AccountResponse> CloseAsync(Actor actor, Guid accountId, CancellationToken ct) =>
        ChangeAsync(actor, accountId, AuditAction.AccountClosed, null, ownerOnly: true, account => account.Close(time.GetUtcNow()), ct);

    public Task<AccountResponse> FreezeAsync(Actor actor, Guid accountId, string reason, CancellationToken ct) =>
        ChangeAsync(actor, accountId, AuditAction.AccountFrozen, reason, ownerOnly: false, account => account.Freeze(), ct);

    public Task<AccountResponse> UnfreezeAsync(Actor actor, Guid accountId, string reason, CancellationToken ct) =>
        ChangeAsync(actor, accountId, AuditAction.AccountUnfrozen, reason, ownerOnly: false, account => account.Unfreeze(), ct);

    /// <summary>Hides other people's account numbers, and names the bank's own side of a posting.</summary>
    internal static string Display(Actor actor, string number, AccountKind kind, Guid? ownerId)
    {
        if (kind == AccountKind.System) return "Simulated cash";
        return actor.IsOperator || ownerId == actor.UserId ? number : new string('*', number.Length - 4) + number[^4..];
    }

    private async Task<AccountResponse> ChangeAsync(
        Actor actor, Guid accountId, AuditAction action, string? reason, bool ownerOnly, Action<Account> change, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var account = (await db.LockAccountsAsync([accountId], ct)).GetValueOrDefault(accountId);
        if (account is not { Kind: AccountKind.Customer }) throw NotFound();

        var isOwner = account.OwnerId == actor.UserId;
        if (ownerOnly && !isOwner) throw NotFound();
        if (!ownerOnly && isOwner) throw OwnAccount();

        change(account);
        db.Audit(actor.UserId, action, account.Id.ToString(), time.GetUtcNow(), reason);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return ToResponse.Compile()(account);
    }

    /// <summary>Every read goes through this filter, so other people's accounts look like they don't exist.</summary>
    private IQueryable<Account> VisibleTo(Actor actor) =>
        db.Accounts.Where(a => a.Kind == AccountKind.Customer && (actor.IsOperator || a.OwnerId == actor.UserId));

    private async Task<string> NewNumberAsync(CancellationToken ct)
    {
        while (true)
        {
            var number = AccountNumber.Generate();
            if (!await db.Accounts.AnyAsync(a => a.Number == number, ct)) return number;
        }
    }

    private static string EscapeLike(string text) => text.Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_");

    internal static BusinessRuleException NotFound() => new(ErrorCode.AccountNotFound, "Account not found.");

    internal static BusinessRuleException OwnAccount() =>
        new(ErrorCode.ConflictOfInterest, "Staff can't carry out operations on their own accounts.");
}
