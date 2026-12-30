namespace BankApp.Domain;

/// <summary>What went wrong, independent of HTTP. The API maps each code to a status.</summary>
public enum ErrorCode
{
    AccountNotFound,
    TransactionNotFound,
    UserNotFound,
    InvalidAmount,
    InsufficientFunds,
    AccountNotActive,
    AccountNotEmpty,
    InvalidStatusChange,
    CurrencyMismatch,
    SameAccount,
    DestinationUnavailable,
    AlreadyReversed,
    NotReversible,
    ConflictOfInterest,
    AccountLimitReached,
    IdempotencyKeyReused,
    PinNotSet,
    PinAlreadySet,
    PinInvalid,
    PinLocked,
    PinTooWeak,
    CredentialsInvalid,
    SessionInvalid,
    EmailTaken,
    PasswordRejected
}

/// <summary>A request that was understood but is not allowed. The message is safe to show to clients.</summary>
public class BusinessRuleException(ErrorCode code, string message) : Exception(message)
{
    public ErrorCode Code { get; } = code;
}
