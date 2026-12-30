using System.Security.Cryptography;

namespace BankApp.Domain;

/// <summary>What a customer quotes to support, e.g. TXN-20260131-7K3M9QW2XB4D. Random, so it can't be guessed.</summary>
public static class TransactionReference
{
    // No 0/O or 1/I/L, which are easily confused when read aloud.
    private const string Alphabet = "23456789ABCDEFGHJKMNPQRSTUVWXYZ";

    public static string Generate(DateTimeOffset now) =>
        $"TXN-{now.UtcDateTime:yyyyMMdd}-{RandomNumberGenerator.GetString(Alphabet, 12)}";
}
