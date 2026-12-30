using BankApp.Api.Contracts;
using BankApp.Api.Infrastructure;
using BankApp.Domain;
using Microsoft.EntityFrameworkCore;

namespace BankApp.Api.Application;

public interface IAdminService
{
    Task<UserResponse> FindUserAsync(string email, CancellationToken ct);
    Task SetRoleAsync(Guid? actorId, Guid userId, string role, bool granted, CancellationToken ct);
    Task<PagedResponse<AuditEventResponse>> GetAuditEventsAsync(string? subjectId, PageQuery page, CancellationToken ct);
}

public class AdminService(BankDbContext db, IAuthService auth, TimeProvider time) : IAdminService
{
    public async Task<UserResponse> FindUserAsync(string email, CancellationToken ct)
    {
        var normalized = email.Trim().ToUpperInvariant();
        var id = await db.Users.Where(u => u.NormalizedEmail == normalized).Select(u => (Guid?)u.Id).SingleOrDefaultAsync(ct);
        return await auth.GetUserAsync(id ?? throw UserNotFound(), ct);
    }

    public async Task SetRoleAsync(Guid? actorId, Guid userId, string role, bool granted, CancellationToken ct)
    {
        if (actorId == userId)
        {
            throw new BusinessRuleException(ErrorCode.ConflictOfInterest, "You can't change your own roles.");
        }

        if (!await db.Users.AnyAsync(u => u.Id == userId, ct)) throw UserNotFound();
        var roleId = await db.Roles.Where(r => r.Name == role).Select(r => r.Id).SingleAsync(ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.LockUserAsync(userId, ct); // So a login in progress can't keep the old roles.
        var changed = granted
            ? await db.Database.ExecuteSqlAsync(
                $"""INSERT INTO "UserRoles" ("UserId", "RoleId") VALUES ({userId}, {roleId}) ON CONFLICT DO NOTHING""", ct)
            : await db.UserRoles.Where(r => r.UserId == userId && r.RoleId == roleId).ExecuteDeleteAsync(ct);
        if (changed == 0) return;

        // Roles are copied into access tokens, so make them log in again to pick up the change now.
        await auth.LogoutEverywhereAsync(userId, ct);
        db.Audit(actorId, granted ? AuditAction.RoleGranted : AuditAction.RoleRemoved, userId.ToString(), time.GetUtcNow(), role);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    public Task<PagedResponse<AuditEventResponse>> GetAuditEventsAsync(string? subjectId, PageQuery page, CancellationToken ct)
    {
        IQueryable<AuditEvent> events = db.AuditEvents;
        if (subjectId != null) events = events.Where(e => e.SubjectId == subjectId);
        return events.OrderByDescending(e => e.Id)
            .Select(e => new AuditEventResponse(e.Id, e.ActorId, e.Action.ToString(), e.SubjectId, e.Reason, e.CreatedAt))
            .ToPageAsync(page, ct);
    }

    private static BusinessRuleException UserNotFound() => new(ErrorCode.UserNotFound, "User not found.");
}
