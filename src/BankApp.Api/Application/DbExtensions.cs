using BankApp.Api.Infrastructure;
using BankApp.Domain;
using Microsoft.EntityFrameworkCore;

namespace BankApp.Api.Application;

public static class DbExtensions
{
    /// <summary>
    /// Locks accounts until the current database transaction ends. Always in id order: if two
    /// transfers between the same accounts locked them in opposite orders, each would wait for the other.
    /// </summary>
    public static async Task<Dictionary<Guid, Account>> LockAccountsAsync(
        this BankDbContext db, IEnumerable<Guid> ids, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction == null)
        {
            throw new InvalidOperationException("Locks only last as long as a transaction; begin one first.");
        }

        var wanted = ids.ToArray();
        var accounts = await db.Accounts
            .FromSql($"""SELECT *, xmin FROM "Accounts" WHERE "Id" = ANY({wanted}) ORDER BY "Id" FOR UPDATE""")
            .ToListAsync(ct);
        return accounts.ToDictionary(a => a.Id);
    }

    public static Task LockUserAsync(this BankDbContext db, Guid userId, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"""SELECT 1 FROM "Users" WHERE "Id" = {userId} FOR UPDATE""", ct);

    public static void Audit(
        this BankDbContext db, Guid? actorId, AuditAction action, string subjectId, DateTimeOffset now, string? reason = null) =>
        db.AuditEvents.Add(new AuditEvent
        {
            ActorId = actorId,
            Action = action,
            SubjectId = subjectId,
            Reason = reason,
            CreatedAt = now
        });

    public static async Task<Contracts.PagedResponse<T>> ToPageAsync<T>(
        this IQueryable<T> query, Contracts.PageQuery page, CancellationToken ct)
    {
        var total = await query.CountAsync(ct);
        var items = await query.Skip((page.Page - 1) * page.PageSize).Take(page.PageSize).ToListAsync(ct);
        return new(items, page.Page, page.PageSize, total);
    }
}
