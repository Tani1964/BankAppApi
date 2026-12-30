using System.Security.Cryptography;
using System.Text.Json;
using BankApp.Api.Contracts;
using BankApp.Api.Infrastructure;
using BankApp.Domain;
using Microsoft.EntityFrameworkCore;

namespace BankApp.Api.Application;

/// <param name="IsReplay">True when this key was used before, so no money moved this time.</param>
public record PaymentResult(ReceiptResponse Receipt, bool IsReplay);

public interface IPaymentService
{
    Task<PaymentResult> DepositAsync(Actor actor, string idempotencyKey, DepositRequest request, CancellationToken ct);
    Task<PaymentResult> WithdrawAsync(Actor actor, string idempotencyKey, WithdrawalRequest request, CancellationToken ct);
    Task<PaymentResult> TransferAsync(Actor actor, string idempotencyKey, TransferRequest request, CancellationToken ct);
    Task<PaymentResult> ReverseAsync(Actor actor, string idempotencyKey, string reference, string reason, CancellationToken ct);
    Task<ReceiptResponse> GetReceiptAsync(Actor actor, string reference, CancellationToken ct);
}

public class PaymentService(BankDbContext db, IPinService pins, TimeProvider time, ILogger<PaymentService> logger) : IPaymentService
{
    /// <summary>Simulated funding: stands in for cash or an incoming bank payment. Operators only.</summary>
    public Task<PaymentResult> DepositAsync(Actor actor, string idempotencyKey, DepositRequest request, CancellationToken ct)
    {
        var (amount, currency) = (request.Amount!.Value, request.Currency!.Value);
        var fingerprint = Fingerprint("deposit", request.AccountNumber, amount, currency, request.Description);
        return PostOnceAsync(actor, idempotencyKey, fingerprint, async context =>
        {
            var id = await FindByNumberAsync(request.AccountNumber, ct) ?? throw AccountService.NotFound();
            var account = (await db.LockAccountsAsync([id], ct))[id];
            if (account.OwnerId == actor.UserId) throw AccountService.OwnAccount();
            return LedgerTransaction.Deposit(await CashAsync(currency, ct), account, amount, currency, request.Description, context);
        }, ct);
    }

    public async Task<PaymentResult> WithdrawAsync(
        Actor actor, string idempotencyKey, WithdrawalRequest request, CancellationToken ct)
    {
        await pins.VerifyAsync(actor.UserId, request.Pin, ct);
        var (accountId, amount, currency) = (request.AccountId!.Value, request.Amount!.Value, request.Currency!.Value);
        var fingerprint = Fingerprint("withdrawal", accountId, amount, currency, request.Description);
        return await PostOnceAsync(actor, idempotencyKey, fingerprint, async context =>
        {
            await EnsureOwnedAsync(actor, accountId, ct);
            var account = (await db.LockAccountsAsync([accountId], ct))[accountId];
            return LedgerTransaction.Withdrawal(account, await CashAsync(currency, ct), amount, currency, request.Description, context);
        }, ct);
    }

    public async Task<PaymentResult> TransferAsync(
        Actor actor, string idempotencyKey, TransferRequest request, CancellationToken ct)
    {
        await pins.VerifyAsync(actor.UserId, request.Pin, ct);
        var (sourceId, amount, currency) = (request.SourceAccountId!.Value, request.Amount!.Value, request.Currency!.Value);
        var fingerprint = Fingerprint("transfer", sourceId, request.DestinationAccountNumber, amount, currency, request.Description);
        return await PostOnceAsync(actor, idempotencyKey, fingerprint, async context =>
        {
            await EnsureOwnedAsync(actor, sourceId, ct);
            var destinationId = await FindByNumberAsync(request.DestinationAccountNumber, ct)
                ?? throw LedgerTransaction.DestinationUnavailable();
            var accounts = await db.LockAccountsAsync([sourceId, destinationId], ct);
            return LedgerTransaction.Transfer(
                accounts[sourceId], accounts[destinationId], amount, currency, request.Description, context);
        }, ct);
    }

    public Task<PaymentResult> ReverseAsync(
        Actor actor, string idempotencyKey, string reference, string reason, CancellationToken ct) =>
        PostOnceAsync(actor, idempotencyKey, Fingerprint("reversal", reference, reason), async context =>
        {
            var original = await db.Transactions.AsNoTracking().Include(t => t.Entries)
                .SingleOrDefaultAsync(t => t.Reference == reference, ct) ?? throw TransactionNotFound();
            var debitedId = original.Entries.Single(e => e.Direction == EntryDirection.Debit).AccountId;
            var creditedId = original.Entries.Single(e => e.Direction == EntryDirection.Credit).AccountId;

            // The cash account isn't locked: its balance isn't stored, so there is nothing to protect.
            var cash = await CashAsync(original.Currency, ct);
            var accounts = await db.LockAccountsAsync(new[] { debitedId, creditedId }.Where(id => id != cash.Id), ct);
            if (accounts.Values.Any(a => a.OwnerId == actor.UserId)) throw AccountService.OwnAccount();

            // Checked under the lock, so a second reversal waits for the first and then sees it.
            if (await db.Transactions.AnyAsync(t => t.ReversesId == original.Id, ct))
            {
                throw new BusinessRuleException(ErrorCode.AlreadyReversed, "This transaction has already been reversed.");
            }

            db.Audit(actor.UserId, AuditAction.TransactionReversed, reference, context.Now, reason);
            return LedgerTransaction.Reverse(original,
                accounts.GetValueOrDefault(debitedId, cash), accounts.GetValueOrDefault(creditedId, cash), reason, context);
        }, ct);

    public async Task<ReceiptResponse> GetReceiptAsync(Actor actor, string reference, CancellationToken ct) =>
        await FindReceiptAsync(actor, t => t.Reference == reference, ct) ?? throw TransactionNotFound();

    /// <summary>
    /// Runs one financial operation at most once per key. The key is saved in the same database
    /// transaction as the money, so either both are kept or neither is: a failed payment can be
    /// retried with the same key, and a successful one can't be repeated.
    /// </summary>
    private async Task<PaymentResult> PostOnceAsync(
        Actor actor, string key, byte[] fingerprint, Func<PostingContext, Task<LedgerTransaction>> post, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var now = time.GetUtcNow();
        var context = new PostingContext(Guid.CreateVersion7(now), TransactionReference.Generate(now), actor.UserId, now);

        // If the same key is being processed right now, PostgreSQL makes this wait for the outcome.
        var claimed = await db.Database.ExecuteSqlAsync($"""
            INSERT INTO "IdempotencyRecords" ("UserId", "Key", "RequestHash", "TransactionId", "CreatedAt")
            VALUES ({actor.UserId}, {key}, {fingerprint}, {context.TransactionId}, {now})
            ON CONFLICT DO NOTHING
            """, ct);

        if (claimed == 0)
        {
            var earlier = await db.IdempotencyRecords.AsNoTracking()
                .SingleAsync(r => r.UserId == actor.UserId && r.Key == key, ct);
            if (!earlier.RequestHash.AsSpan().SequenceEqual(fingerprint))
            {
                throw new BusinessRuleException(ErrorCode.IdempotencyKeyReused,
                    "This Idempotency-Key was already used for a different request.");
            }

            return new(await ReceiptAsync(actor, earlier.TransactionId, ct), IsReplay: true);
        }

        var posted = await post(context);
        db.Transactions.Add(posted);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        logger.LogInformation("{Type} {Reference} posted by {UserId}", posted.Type, posted.Reference, actor.UserId);
        return new(await ReceiptAsync(actor, posted.Id, ct), IsReplay: false);
    }

    private async Task<ReceiptResponse> ReceiptAsync(Actor actor, Guid transactionId, CancellationToken ct) =>
        await FindReceiptAsync(actor, t => t.Id == transactionId, ct) ?? throw TransactionNotFound();

    private async Task<ReceiptResponse?> FindReceiptAsync(
        Actor actor, System.Linq.Expressions.Expression<Func<LedgerTransaction, bool>> which, CancellationToken ct)
    {
        var found = await db.Transactions.AsNoTracking().Where(which).Select(t => new
        {
            Transaction = t,
            Entries = t.Entries.Select(e => new
            {
                e.AccountId,
                e.Account.Number,
                e.Account.Kind,
                e.Account.OwnerId,
                e.Direction,
                e.BalanceAfter
            }).ToList(),
            Reverses = db.Transactions.Where(o => o.Id == t.ReversesId).Select(o => o.Reference).FirstOrDefault(),
            ReversedBy = db.Transactions.Where(r => r.ReversesId == t.Id).Select(r => r.Reference).FirstOrDefault()
        }).SingleOrDefaultAsync(ct);

        if (found == null || !(actor.IsOperator || found.Entries.Any(e => e.OwnerId == actor.UserId))) return null;

        string Side(EntryDirection direction)
        {
            var entry = found.Entries.Single(e => e.Direction == direction);
            return AccountService.Display(actor, entry.Number, entry.Kind, entry.OwnerId);
        }

        var t = found.Transaction;
        return new(
            t.Reference, t.Type, found.ReversedBy == null ? TransactionStatus.Completed : TransactionStatus.Reversed,
            t.Amount, t.Currency, t.Description, t.CreatedAt, Side(EntryDirection.Debit), Side(EntryDirection.Credit),
            found.Reverses, found.ReversedBy,
            [.. found.Entries
                .Where(e => e.Kind == AccountKind.Customer && (actor.IsOperator || e.OwnerId == actor.UserId))
                .Select(e => new ReceiptEntry(e.AccountId, e.Number, e.Direction, e.BalanceAfter!.Value))]);
    }

    private Task<Account> CashAsync(Currency currency, CancellationToken ct)
    {
        var id = BankDbContext.CashAccountId(currency);
        return db.Accounts.SingleAsync(a => a.Id == id, ct);
    }

    private Task<Guid?> FindByNumberAsync(string number, CancellationToken ct) =>
        db.Accounts.Where(a => a.Number == number && a.Kind == AccountKind.Customer)
            .Select(a => (Guid?)a.Id).SingleOrDefaultAsync(ct);

    // Checked before locking, so nobody can hold up someone else's account by naming it.
    private async Task EnsureOwnedAsync(Actor actor, Guid accountId, CancellationToken ct)
    {
        if (!await db.Accounts.AnyAsync(a => a.Id == accountId && a.OwnerId == actor.UserId, ct))
        {
            throw AccountService.NotFound();
        }
    }

    // The PIN is deliberately left out: nothing derived from it should be stored here.
    private static byte[] Fingerprint(params object?[] parts) =>
        SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(parts.Select(p => p switch
        {
            decimal amount => amount.ToString("F2"), // 10 and 10.00 are the same request.
            _ => p?.ToString()
        })));

    private static BusinessRuleException TransactionNotFound() =>
        new(ErrorCode.TransactionNotFound, "Transaction not found.");
}
