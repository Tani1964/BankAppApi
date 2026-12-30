using System.Net;
using System.Net.Http.Json;
using BankApp.IntegrationTests.Support;

namespace BankApp.IntegrationTests;

public class PinTests(BankApi api) : IClassFixture<BankApi>
{
    [Fact]
    public async Task MovingMoney_NeedsAPin()
    {
        var client = await api.NewUserAsync(withPin: false);
        var account = await client.OpenAccountAsync();
        await api.FundAsync(account, 100);

        await (await client.WithdrawAsync(account, 10)).AssertProblemAsync(HttpStatusCode.UnprocessableEntity, "pinNotSet");
    }

    [Fact]
    public async Task SettingAPin_NeedsThePassword_AndHappensOnce()
    {
        var client = await api.NewUserAsync(withPin: false);
        Task<HttpResponseMessage> Create(string pin, string password) =>
            client.Http.PostAsJsonAsync("/api/v1/me/pin", new { pin, password });

        await (await Create(BankApi.Pin, "wrong password")).AssertProblemAsync(HttpStatusCode.Unauthorized);
        await (await Create("123456", BankApi.Password)).AssertProblemAsync(HttpStatusCode.BadRequest, "pinTooWeak");
        Assert.Equal(HttpStatusCode.NoContent, (await Create(BankApi.Pin, BankApi.Password)).StatusCode);
        await (await Create("730582", BankApi.Password)).AssertProblemAsync(HttpStatusCode.Conflict, "pinAlreadySet");
    }

    [Fact]
    public async Task ManyGuessesAtOnce_GetFiveTries_ThenEvenTheRightPinIsRefused()
    {
        var (client, account) = await api.NewCustomerAsync(100);

        var guesses = await Task.WhenAll(Enumerable.Range(0, 12).Select(i => client.WithdrawAsync(account, 10, pin: $"90817{i % 10}")));

        // The fifth wrong guess is the one that locks it, and everything after is refused unchecked.
        Assert.Equal(4, guesses.Count(r => r.StatusCode == HttpStatusCode.Forbidden));
        Assert.Equal(8, guesses.Count(r => r.StatusCode == HttpStatusCode.Locked));
        await (await client.WithdrawAsync(account, 10)).AssertProblemAsync(HttpStatusCode.Locked, "pinLocked");
        Assert.Equal(100, await api.BalanceAsync(account));
    }

    [Fact]
    public async Task ALockedPin_CanBeResetWithThePassword()
    {
        var (client, account) = await api.NewCustomerAsync(100);
        for (var i = 0; i < 5; i++) await client.WithdrawAsync(account, 10, pin: "908171");

        var reset = await client.Http.PostAsJsonAsync("/api/v1/me/pin/reset", new { newPin = "730582", password = BankApi.Password });

        Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await client.WithdrawAsync(account, 10, pin: "730582")).StatusCode);
        await (await client.WithdrawAsync(account, 10)).AssertProblemAsync(HttpStatusCode.Forbidden, "pinInvalid");
    }

    [Fact]
    public async Task ChangingAPin_NeedsTheCurrentOne()
    {
        var (client, account) = await api.NewCustomerAsync(100);
        Task<HttpResponseMessage> Change(string currentPin) =>
            client.Http.PutAsJsonAsync("/api/v1/me/pin", new { currentPin, newPin = "730582" });

        await (await Change("908171")).AssertProblemAsync(HttpStatusCode.Forbidden, "pinInvalid");
        Assert.Equal(HttpStatusCode.NoContent, (await Change(BankApi.Pin)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await client.WithdrawAsync(account, 10, pin: "730582")).StatusCode);
    }
}

// Moves the clock, so it has an application and database to itself.
public class PinLockExpiryTests(BankApi api) : IClassFixture<BankApi>
{
    [Fact]
    public async Task ALockedPin_WorksAgainLater()
    {
        var (client, account) = await api.NewCustomerAsync(100);
        for (var i = 0; i < 5; i++) await client.WithdrawAsync(account, 10, pin: "908171");

        api.Clock.Advance(TimeSpan.FromMinutes(29));
        await (await client.WithdrawAsync(account, 10)).AssertProblemAsync(HttpStatusCode.Locked);

        api.Clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(HttpStatusCode.Created, (await client.WithdrawAsync(account, 10)).StatusCode);
    }
}
