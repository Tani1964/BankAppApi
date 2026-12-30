namespace BankApp.Api.Infrastructure.Identity;

/// <summary>One login on one device. Access tokens name their session, so ending it stops them at once.</summary>
public class Session
{
    public Guid Id { get; init; }
    public Guid UserId { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset ExpiresAt { get; init; }
    public DateTimeOffset? RevokedAt { get; set; }
}

/// <summary>A single-use refresh token. Only its hash is stored.</summary>
public class RefreshToken
{
    public Guid Id { get; init; }
    public Guid SessionId { get; init; }
    public Session Session { get; init; } = null!;
    public required byte[] TokenHash { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? UsedAt { get; set; }
}

/// <summary>A user's transaction PIN, kept apart from the user so it is only loaded to be checked.</summary>
public class TransactionPin
{
    public Guid UserId { get; init; }
    public required string Hash { get; set; }
    public int FailedAttempts { get; set; }
    public DateTimeOffset? LockedUntil { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
