namespace BankApp.Api.Infrastructure;

public enum AuditAction
{
    AccountOpened,
    AccountFrozen,
    AccountUnfrozen,
    AccountClosed,
    TransactionReversed,
    RoleGranted,
    RoleRemoved,
    PinCreated,
    PinChanged,
    PinReset,
    PinLocked,
    PasswordChanged,
    RefreshTokenReused
}

/// <summary>Who did what to which record. Append-only, enforced by the database.</summary>
public class AuditEvent
{
    public long Id { get; init; }

    /// <summary>Null when it was done from the command line.</summary>
    public Guid? ActorId { get; init; }
    public AuditAction Action { get; init; }
    public required string SubjectId { get; init; }
    public string? Reason { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}
