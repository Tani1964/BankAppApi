using BankApp.Api.Contracts;
using BankApp.Api.Infrastructure;
using BankApp.Api.Infrastructure.Identity;
using BankApp.Domain;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BankApp.Api.Application;

public interface IAuthService
{
    Task<UserResponse> RegisterAsync(RegisterRequest request, CancellationToken ct);
    Task<TokenResponse> LoginAsync(LoginRequest request, CancellationToken ct);
    Task<TokenResponse> RefreshAsync(string refreshToken, CancellationToken ct);
    Task LogoutAsync(Guid sessionId, CancellationToken ct);
    Task LogoutEverywhereAsync(Guid userId, CancellationToken ct);
    Task ChangePasswordAsync(Guid userId, ChangePasswordRequest request, CancellationToken ct);
    Task<UserResponse> GetUserAsync(Guid userId, CancellationToken ct);

    /// <summary>Asks for the password again before something sensitive. Counts towards lockout.</summary>
    Task ConfirmPasswordAsync(Guid userId, string password, CancellationToken ct);
}

public class AuthService(
    BankDbContext db, UserManager<AppUser> users, TokenService tokens, IOptions<JwtOptions> jwt,
    TimeProvider time, ILogger<AuthService> logger) : IAuthService
{
    private static readonly PasswordHasher<AppUser> Hasher = new();
    private static readonly string UnusedHash = Hasher.HashPassword(null!, Guid.NewGuid().ToString());

    public async Task<UserResponse> RegisterAsync(RegisterRequest request, CancellationToken ct)
    {
        var email = request.Email.Trim();
        var user = new AppUser
        {
            Id = Guid.CreateVersion7(),
            UserName = email,
            Email = email,
            FirstName = request.FirstName.Trim(),
            LastName = request.LastName.Trim(),
            CreatedAt = time.GetUtcNow()
        };

        try
        {
            EnsureSucceeded(await users.CreateAsync(user, request.Password));
        }
        catch (DbUpdateException exception) when (exception.IsUniqueViolation())
        {
            throw EmailTaken(); // Two people registered the same address at the same moment.
        }

        return new(user.Id, user.FirstName, user.LastName, user.Email, [], HasPin: false);
    }

    public async Task<TokenResponse> LoginAsync(LoginRequest request, CancellationToken ct)
    {
        var email = users.NormalizeEmail(request.Email.Trim());
        var id = await db.Users.Where(u => u.NormalizedEmail == email).Select(u => (Guid?)u.Id).SingleOrDefaultAsync(ct);
        return await WithPasswordAsync(id, request.Password, async user =>
        {
            var now = time.GetUtcNow();
            var session = new Session
            {
                Id = Guid.CreateVersion7(now),
                UserId = user.Id,
                CreatedAt = now,
                ExpiresAt = now.AddDays(jwt.Value.SessionDays)
            };
            db.Sessions.Add(session);
            return await IssueTokensAsync(user, session, ct);
        }, ct);
    }

    public async Task<TokenResponse> RefreshAsync(string refreshToken, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var hash = TokenService.HashRefreshToken(refreshToken);
        var token = await db.RefreshTokens.AsNoTracking().Include(t => t.Session)
            .SingleOrDefaultAsync(t => t.TokenHash == hash, ct);

        if (token == null || token.Session.RevokedAt != null || token.Session.ExpiresAt <= now)
        {
            throw SessionInvalid();
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        // One atomic statement decides who gets to use the token, even if it arrives twice at once.
        var claimed = await db.RefreshTokens.Where(t => t.Id == token.Id && t.UsedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(t => t.UsedAt, now), ct);

        if (claimed == 0)
        {
            // Used twice means someone else has a copy, and we can't tell who is genuine. End the session.
            await RevokeSessionsAsync(s => s.Id == token.SessionId, ct);
            db.Audit(token.Session.UserId, AuditAction.RefreshTokenReused, token.SessionId.ToString(), now);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            logger.LogWarning("Refresh token reused; session {SessionId} revoked", token.SessionId);
            throw SessionInvalid();
        }

        var user = await db.Users.SingleAsync(u => u.Id == token.Session.UserId, ct);
        var response = await IssueTokensAsync(user, token.Session, ct);
        await transaction.CommitAsync(ct);
        return response;
    }

    public Task LogoutAsync(Guid sessionId, CancellationToken ct) => RevokeSessionsAsync(s => s.Id == sessionId, ct);

    public Task LogoutEverywhereAsync(Guid userId, CancellationToken ct) => RevokeSessionsAsync(s => s.UserId == userId, ct);

    public Task ChangePasswordAsync(Guid userId, ChangePasswordRequest request, CancellationToken ct) =>
        WithPasswordAsync(userId, request.CurrentPassword, async user =>
        {
            EnsureSucceeded(await users.ChangePasswordAsync(user, request.CurrentPassword, request.NewPassword));
            await RevokeSessionsAsync(s => s.UserId == userId, ct);
            db.Audit(userId, AuditAction.PasswordChanged, userId.ToString(), time.GetUtcNow());
            return await db.SaveChangesAsync(ct);
        }, ct);

    public async Task<UserResponse> GetUserAsync(Guid userId, CancellationToken ct)
    {
        var user = await db.Users.AsNoTracking().SingleAsync(u => u.Id == userId, ct);
        var hasPin = await db.Pins.AnyAsync(p => p.UserId == userId, ct);
        return new(user.Id, user.FirstName, user.LastName, user.Email!, [.. await users.GetRolesAsync(user)], hasPin);
    }

    public Task ConfirmPasswordAsync(Guid userId, string password, CancellationToken ct) =>
        WithPasswordAsync(userId, password, Task.FromResult, ct);

    /// <summary>
    /// Runs an action if the password is right, holding the user's row for the whole time. Without
    /// that, a hundred guesses sent at once could all be checked before the first failure was
    /// counted, and a login already in progress could survive a password change.
    /// </summary>
    private async Task<T> WithPasswordAsync<T>(
        Guid? userId, string password, Func<AppUser, Task<T>> action, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var user = userId == null
            ? null
            : (await db.Users.FromSql($"""SELECT * FROM "Users" WHERE "Id" = {userId} FOR UPDATE""").ToListAsync(ct)).Single();

        if (user == null || await users.IsLockedOutAsync(user))
        {
            // Do the same amount of work, so the response time doesn't reveal which emails exist.
            Hasher.VerifyHashedPassword(null!, UnusedHash, password);
            throw CredentialsInvalid();
        }

        if (!await users.CheckPasswordAsync(user, password))
        {
            await users.AccessFailedAsync(user);
            await transaction.CommitAsync(CancellationToken.None); // Hanging up doesn't undo a wrong guess.
            if (await users.IsLockedOutAsync(user)) logger.LogWarning("Login locked for {UserId}: too many wrong passwords", user.Id);
            throw CredentialsInvalid();
        }

        await users.ResetAccessFailedCountAsync(user);
        var result = await action(user);
        await transaction.CommitAsync(ct);
        return result;
    }

    private async Task<TokenResponse> IssueTokensAsync(AppUser user, Session session, CancellationToken ct)
    {
        var (refreshToken, hash) = TokenService.CreateRefreshToken();
        db.RefreshTokens.Add(new RefreshToken
        {
            Id = Guid.CreateVersion7(),
            SessionId = session.Id,
            TokenHash = hash,
            CreatedAt = time.GetUtcNow()
        });
        await db.SaveChangesAsync(ct);

        var accessToken = tokens.CreateAccessToken(user, await users.GetRolesAsync(user), session.Id);
        return new(accessToken, "Bearer", jwt.Value.AccessTokenMinutes * 60, refreshToken);
    }

    private Task<int> RevokeSessionsAsync(
        System.Linq.Expressions.Expression<Func<Session, bool>> which, CancellationToken ct) =>
        db.Sessions.Where(which).Where(s => s.RevokedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.RevokedAt, time.GetUtcNow()), ct);

    private static void EnsureSucceeded(IdentityResult result)
    {
        if (result.Succeeded) return;
        if (result.Errors.Any(e => e.Code is "DuplicateEmail" or "DuplicateUserName")) throw EmailTaken();
        throw new BusinessRuleException(ErrorCode.PasswordRejected,
            string.Join(" ", result.Errors.Select(e => e.Description)));
    }

    private static BusinessRuleException EmailTaken() =>
        new(ErrorCode.EmailTaken, "An account with this email already exists.");

    private static BusinessRuleException CredentialsInvalid() =>
        new(ErrorCode.CredentialsInvalid, "Wrong email or password, or too many attempts. Please try again later.");

    private static BusinessRuleException SessionInvalid() =>
        new(ErrorCode.SessionInvalid, "Your session has ended. Please log in again.");
}
