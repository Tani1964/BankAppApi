namespace BankApp.Api.Infrastructure;

/// <summary>Remembers which transaction a client's Idempotency-Key produced.</summary>
public class IdempotencyRecord
{
    public Guid UserId { get; init; }
    public required string Key { get; init; }
    public required byte[] RequestHash { get; init; }
    public Guid TransactionId { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}
