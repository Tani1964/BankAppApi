using System.Data;
using BankApp.Api.Contracts;
using BankApp.Api.Infrastructure;
using BankApp.Domain;
using Microsoft.EntityFrameworkCore;

namespace BankApp.Api.Application;

public interface IReconciliationService
{
    Task<ReconciliationReport> RunAsync(CancellationToken ct);
}

/// <summary>Recalculates everything from the ledger entries and compares it with what is stored.</summary>
public class ReconciliationService(BankDbContext db, TimeProvider time) : IReconciliationService
{
    public async Task<ReconciliationReport> RunAsync(CancellationToken ct)
    {
        // One snapshot for every query, so payments made meanwhile can't look like errors.
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);

        var positions = db.Accounts.Select(a => new
        {
            a.Id,
            a.Kind,
            a.Currency,
            a.Balance,
            Debits = db.Entries.Where(e => e.AccountId == a.Id && e.Direction == EntryDirection.Debit).Sum(e => e.Amount),
            Credits = db.Entries.Where(e => e.AccountId == a.Id && e.Direction == EntryDirection.Credit).Sum(e => e.Amount)
        });

        var mismatches = await positions
            .Where(p => p.Kind == AccountKind.Customer && p.Balance != p.Credits - p.Debits)
            .OrderBy(p => p.Id).Take(100)
            .Select(p => new BalanceMismatch(p.Id, p.Balance, p.Credits - p.Debits)).ToListAsync(ct);

        var unbalanced = await db.Transactions
            .Where(t => t.Entries.Where(e => e.Direction == EntryDirection.Debit).Sum(e => e.Amount) != t.Amount
                || t.Entries.Where(e => e.Direction == EntryDirection.Credit).Sum(e => e.Amount) != t.Amount)
            .OrderBy(t => t.Id).Take(100).Select(t => t.Reference).ToListAsync(ct);

        var entryTotals = await db.Entries
            .GroupBy(e => new { e.Account.Currency, e.Account.Kind, e.Direction })
            .Select(g => new { g.Key.Currency, g.Key.Kind, g.Key.Direction, Amount = g.Sum(e => e.Amount) })
            .ToListAsync(ct);
        var balances = await db.Accounts.Where(a => a.Kind == AccountKind.Customer)
            .GroupBy(a => a.Currency).Select(g => new { g.Key, Amount = g.Sum(a => a.Balance) })
            .ToDictionaryAsync(g => g.Key, g => g.Amount, ct);

        var totals = Enum.GetValues<Currency>().Select(currency =>
        {
            decimal Sum(EntryDirection direction, AccountKind? kind = null) => entryTotals
                .Where(t => t.Currency == currency && t.Direction == direction && (kind == null || t.Kind == kind))
                .Sum(t => t.Amount);

            // Cash is something the bank has, so a debit increases it.
            return new CurrencyTotal(currency, Sum(EntryDirection.Debit), Sum(EntryDirection.Credit),
                balances.GetValueOrDefault(currency),
                Sum(EntryDirection.Debit, AccountKind.System) - Sum(EntryDirection.Credit, AccountKind.System));
        }).ToList();

        var isBalanced = mismatches.Count == 0 && unbalanced.Count == 0
            && totals.All(t => t.Debits == t.Credits && t.CustomerBalances == t.SimulatedCash);

        return new(isBalanced, time.GetUtcNow(),
            await db.Accounts.CountAsync(a => a.Kind == AccountKind.Customer, ct), await db.Transactions.CountAsync(ct),
            totals, mismatches, unbalanced);
    }
}
