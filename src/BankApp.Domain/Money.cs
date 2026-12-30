namespace BankApp.Domain;

/// <summary>Supported currencies. All of them have two decimal places.</summary>
public enum Currency
{
    NGN,
    USD,
    GBP,
    EUR
}

public static class Money
{
    public const int DecimalPlaces = 2;
    public const decimal MaxTransactionAmount = 1_000_000_000m;

    /// <summary>
    /// Amounts are rejected, never rounded: silently turning 10.005 into 10.00 or 10.01
    /// would move a different sum from the one the customer approved.
    /// </summary>
    public static bool IsValidAmount(decimal amount) =>
        amount is > 0 and <= MaxTransactionAmount && decimal.Round(amount, DecimalPlaces) == amount;

    public static void EnsureValidAmount(decimal amount)
    {
        if (!IsValidAmount(amount))
        {
            throw new BusinessRuleException(ErrorCode.InvalidAmount,
                $"Amount must be more than 0, at most {MaxTransactionAmount:N0}, and have no more than {DecimalPlaces} decimal places.");
        }
    }
}
