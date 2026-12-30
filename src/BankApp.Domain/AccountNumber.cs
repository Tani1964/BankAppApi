using System.Security.Cryptography;

namespace BankApp.Domain;

/// <summary>Ten digits: nine random ones and a Luhn check digit, which catches most typing mistakes.</summary>
public static class AccountNumber
{
    public const int Length = 10;

    public static string Generate()
    {
        var body = RandomNumberGenerator.GetInt32(100_000_000, 1_000_000_000).ToString();
        return body + CheckDigit(body);
    }

    public static bool IsValid(string? number) =>
        number is { Length: Length } && number.All(char.IsAsciiDigit) && number[^1] == CheckDigit(number[..^1]);

    private static char CheckDigit(string body)
    {
        var sum = 0;
        for (var i = 0; i < body.Length; i++)
        {
            var digit = body[body.Length - 1 - i] - '0';
            if (i % 2 == 0) digit = digit * 2 > 9 ? digit * 2 - 9 : digit * 2;
            sum += digit;
        }

        return (char)('0' + (10 - sum % 10) % 10);
    }
}
