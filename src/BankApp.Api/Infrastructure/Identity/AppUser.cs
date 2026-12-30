using Microsoft.AspNetCore.Identity;

namespace BankApp.Api.Infrastructure.Identity;

public class AppUser : IdentityUser<Guid>
{
    public required string FirstName { get; set; }
    public required string LastName { get; set; }
    public DateTimeOffset CreatedAt { get; init; }
}

/// <summary>Staff roles. Someone with neither is an ordinary customer.</summary>
public static class Roles
{
    /// <summary>Bank staff: fund accounts, freeze them and reverse transactions.</summary>
    public const string Operator = "Operator";

    /// <summary>Assigns roles, reads the audit log and runs reconciliation. Cannot move money.</summary>
    public const string Admin = "Admin";

    public static readonly string[] All = [Operator, Admin];
}
