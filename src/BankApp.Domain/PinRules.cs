namespace BankApp.Domain;

public static class PinRules
{
    public const int Length = 6;

    public static void EnsureAcceptable(string pin)
    {
        if (pin.Length != Length || !pin.All(char.IsAsciiDigit))
        {
            throw new BusinessRuleException(ErrorCode.PinTooWeak, $"The PIN must be {Length} digits.");
        }

        var steps = pin.Zip(pin.Skip(1), (a, b) => b - a).Distinct().ToList();
        if (steps is [0] or [1] or [-1])
        {
            throw new BusinessRuleException(ErrorCode.PinTooWeak,
                "The PIN is too easy to guess. Avoid repeated or consecutive digits.");
        }
    }
}
