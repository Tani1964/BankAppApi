using System.ComponentModel.DataAnnotations;

namespace BankApp.Api.Application;

public class JwtOptions
{
    public const string Section = "Jwt";

    /// <summary>Signs access tokens. Whoever has it can log in as anyone, so it never goes in source control.</summary>
    [Required, MinLength(32)] public string Key { get; init; } = "";
    [Required] public string Issuer { get; init; } = "bankapp";
    [Required] public string Audience { get; init; } = "bankapp-api";
    [Range(1, 60)] public int AccessTokenMinutes { get; init; } = 10;
    [Range(1, 90)] public int SessionDays { get; init; } = 14;
}

public class PinOptions
{
    public const string Section = "Pin";

    /// <summary>
    /// Mixed into every PIN hash. There are only a million PINs, so a stolen database could be
    /// cracked quickly without a secret that isn't stored in it. Changing this invalidates all PINs.
    /// </summary>
    [Required, MinLength(32)] public string Pepper { get; init; } = "";
    [Range(1, 10)] public int MaxAttempts { get; init; } = 5;
    [Range(1, 1440)] public int LockMinutes { get; init; } = 30;
}

public class RateLimitOptions
{
    public const string Section = "RateLimits";

    [Range(1, int.MaxValue)] public int AuthPerMinute { get; init; } = 10;
    [Range(1, int.MaxValue)] public int PaymentsPerMinute { get; init; } = 30;
    [Range(1, int.MaxValue)] public int GeneralPerMinute { get; init; } = 300;
}
