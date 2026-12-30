using BankApp.Api.Application;
using BankApp.Api.Contracts;
using BankApp.Api.Infrastructure.Identity;
using BankApp.Domain;
using Microsoft.EntityFrameworkCore;

namespace BankApp.Api.Infrastructure;

/// <summary>
/// Made-up people and payments for local development. The password is public, so this refuses to
/// run anywhere else. It uses the same services as the API, so the demo ledger balances too.
/// </summary>
public class DemoData(
    BankDbContext db, IAuthService auth, IAdminService admin, IAccountService accounts, IPinService pins,
    IPaymentService payments, IHostEnvironment environment)
{
    public const string Password = "Demo-password-1";
    public const string Pin = "482913";

    public async Task SeedAsync(CancellationToken ct = default)
    {
        if (!environment.IsDevelopment())
        {
            throw new InvalidOperationException("Demo data can only be added in the Development environment.");
        }

        if (await db.Users.AnyAsync(ct)) return;

        var adminUser = await AddUserAsync("Demo", "Admin", "admin@example.test", ct);
        var operatorUser = await AddUserAsync("Demo", "Operator", "operator@example.test", ct);
        await admin.SetRoleAsync(null, adminUser, Roles.Admin, granted: true, ct);
        await admin.SetRoleAsync(null, operatorUser, Roles.Operator, granted: true, ct);

        var ada = new Actor(await AddUserAsync("Ada", "Example", "ada@example.test", ct), Guid.Empty, false);
        var bola = new Actor(await AddUserAsync("Bola", "Example", "bola@example.test", ct), Guid.Empty, false);
        await pins.CreateAsync(ada.UserId, new(Pin, Password), ct);
        await pins.CreateAsync(bola.UserId, new(Pin, Password), ct);

        var adaCurrent = await accounts.OpenAsync(ada, new("Ada everyday", AccountType.Current, Currency.NGN), ct);
        await accounts.OpenAsync(ada, new("Ada savings", AccountType.Savings, Currency.NGN), ct);
        var bolaCurrent = await accounts.OpenAsync(bola, new("Bola everyday", AccountType.Current, Currency.NGN), ct);

        var staff = new Actor(operatorUser, Guid.Empty, true);
        await payments.DepositAsync(staff, "demo-deposit-1", new(adaCurrent.Number, 250_000m, Currency.NGN, "Opening deposit"), ct);
        await payments.TransferAsync(ada, "demo-transfer-1", new(adaCurrent.Id, bolaCurrent.Number, 15_000m, Currency.NGN, Pin, "Lunch club"), ct);
        await payments.WithdrawAsync(bola, "demo-withdrawal-1", new(bolaCurrent.Id, 2_500m, Currency.NGN, Pin, "Cash"), ct);
    }

    private async Task<Guid> AddUserAsync(string first, string last, string email, CancellationToken ct) =>
        (await auth.RegisterAsync(new(first, last, email, Password), ct)).Id;
}
