using BankApp.Api.Application;
using BankApp.Api.Infrastructure;
using BankApp.Api.Infrastructure.Identity;
using BankApp.Domain;
using Microsoft.EntityFrameworkCore;

namespace BankApp.Api;

/// <summary>
/// Maintenance commands, run instead of the web server:
/// <c>migrate</c>, and <c>grant-role someone@example.com Admin</c> to create the first admin.
/// </summary>
public static class CommandLine
{
    public static async Task<bool> TryRunAsync(string[] args, WebApplication app)
    {
        if (args is not ["migrate"] and not ["grant-role", _, _]) return false;

        await using var scope = app.Services.CreateAsyncScope();
        var provider = scope.ServiceProvider;

        if (args is ["grant-role", var email, var requested])
        {
            var role = Roles.All.FirstOrDefault(r => r.Equals(requested, StringComparison.OrdinalIgnoreCase));
            if (role == null)
            {
                Fail($"Unknown role. Use one of: {string.Join(", ", Roles.All)}.");
                return true;
            }

            var admin = provider.GetRequiredService<IAdminService>();
            try
            {
                var user = await admin.FindUserAsync(email, CancellationToken.None);
                await admin.SetRoleAsync(null, user.Id, role, granted: true, CancellationToken.None);
                Console.WriteLine($"{email} now has the {role} role. They need to log in again.");
            }
            catch (BusinessRuleException exception)
            {
                Fail(exception.Message);
            }
        }
        else
        {
            await provider.GetRequiredService<BankDbContext>().Database.MigrateAsync();
            Console.WriteLine("The database is up to date.");
        }

        return true;
    }

    private static void Fail(string message)
    {
        Console.Error.WriteLine(message);
        Environment.ExitCode = 1;
    }
}
