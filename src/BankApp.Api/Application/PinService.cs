using System.Security.Cryptography;
using System.Text;
using BankApp.Api.Contracts;
using BankApp.Api.Infrastructure;
using BankApp.Api.Infrastructure.Identity;
using BankApp.Domain;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BankApp.Api.Application;

public interface IPinService
{
    Task CreateAsync(Guid userId, CreatePinRequest request, CancellationToken ct);
    Task ChangeAsync(Guid userId, ChangePinRequest request, CancellationToken ct);
    Task ResetAsync(Guid userId, ResetPinRequest request, CancellationToken ct);

    /// <summary>Throws unless the PIN is right. Wrong attempts are counted even if the payment then fails.</summary>
    Task VerifyAsync(Guid userId, string pin, CancellationToken ct);
}

public class PinService(
    BankDbContext db, IAuthService auth, IOptions<PinOptions> options, TimeProvider time) : IPinService
{
    private static readonly PasswordHasher<TransactionPin> Hasher = new();

    public async Task CreateAsync(Guid userId, CreatePinRequest request, CancellationToken ct)
    {
        PinRules.EnsureAcceptable(request.Pin);
        await auth.ConfirmPasswordAsync(userId, request.Password, ct);

        var now = time.GetUtcNow();
        db.Pins.Add(new TransactionPin { UserId = userId, Hash = Hash(userId, request.Pin), UpdatedAt = now });
        db.Audit(userId, AuditAction.PinCreated, userId.ToString(), now);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException exception) when (exception.IsUniqueViolation())
        {
            throw new BusinessRuleException(ErrorCode.PinAlreadySet, "You already have a PIN. Change or reset it instead.");
        }
    }

    public async Task ChangeAsync(Guid userId, ChangePinRequest request, CancellationToken ct)
    {
        PinRules.EnsureAcceptable(request.NewPin);
        await VerifyAsync(userId, request.CurrentPin, ct);
        await ReplaceAsync(userId, request.NewPin, AuditAction.PinChanged, ct);
    }

    public async Task ResetAsync(Guid userId, ResetPinRequest request, CancellationToken ct)
    {
        PinRules.EnsureAcceptable(request.NewPin);
        await auth.ConfirmPasswordAsync(userId, request.Password, ct);
        await ReplaceAsync(userId, request.NewPin, AuditAction.PinReset, ct);
    }

    public async Task VerifyAsync(Guid userId, string pin, CancellationToken ct)
    {
        // Its own short transaction, holding the row: attempts are checked one at a time.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var stored = (await db.Pins
            .FromSql($"""SELECT * FROM "TransactionPins" WHERE "UserId" = {userId} FOR UPDATE""")
            .ToListAsync(ct)).SingleOrDefault() ?? throw NotSet();

        var now = time.GetUtcNow();
        if (stored.LockedUntil > now) throw Locked();

        var correct = Hasher.VerifyHashedPassword(stored, stored.Hash, Pepper(userId, pin)) != PasswordVerificationResult.Failed;
        stored.FailedAttempts = correct ? 0 : stored.FailedAttempts + 1;
        stored.LockedUntil = null;
        var nowLocked = stored.FailedAttempts >= options.Value.MaxAttempts;
        if (nowLocked)
        {
            stored.FailedAttempts = 0;
            stored.LockedUntil = now.AddMinutes(options.Value.LockMinutes);
            db.Audit(userId, AuditAction.PinLocked, userId.ToString(), now);
        }

        // Not cancellable: hanging up doesn't undo a wrong guess.
        await db.SaveChangesAsync(CancellationToken.None);
        await transaction.CommitAsync(CancellationToken.None);

        if (nowLocked) throw Locked();
        if (!correct) throw new BusinessRuleException(ErrorCode.PinInvalid, "The transaction PIN is wrong.");
    }

    private async Task ReplaceAsync(Guid userId, string pin, AuditAction action, CancellationToken ct)
    {
        var stored = await db.Pins.SingleOrDefaultAsync(p => p.UserId == userId, ct) ?? throw NotSet();
        var now = time.GetUtcNow();
        stored.Hash = Hash(userId, pin);
        stored.FailedAttempts = 0;
        stored.LockedUntil = null;
        stored.UpdatedAt = now;
        db.Audit(userId, action, userId.ToString(), now);
        await db.SaveChangesAsync(ct);
    }

    private string Hash(Guid userId, string pin) => Hasher.HashPassword(null!, Pepper(userId, pin));

    private string Pepper(Guid userId, string pin) => Convert.ToBase64String(
        HMACSHA256.HashData(Encoding.UTF8.GetBytes(options.Value.Pepper), Encoding.UTF8.GetBytes($"{userId}:{pin}")));

    private static BusinessRuleException NotSet() =>
        new(ErrorCode.PinNotSet, "Set a transaction PIN before moving money.");

    private static BusinessRuleException Locked() =>
        new(ErrorCode.PinLocked, "Too many wrong PINs. Try again later, or reset your PIN with your password.");
}
