using System.Net;
using System.Net.Http.Json;
using BankApp.Api.Contracts;
using BankApp.IntegrationTests.Support;

namespace BankApp.IntegrationTests;

public class IdempotencyAndConcurrencyTests(BankApi api) : IClassFixture<BankApi>, IAsyncLifetime
{
    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => Assert.True((await api.ReconcileAsync()).IsBalanced);

    [Fact]
    public async Task TheSameRequestSentAtOnce_MovesMoneyOnce_AndGetsTheSameReceipt()
    {
        var (client, account) = await api.NewCustomerAsync(100);

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => client.WithdrawAsync(account, 10, key: "same-key-1")));

        var receipts = await Task.WhenAll(responses.Select(r => r.ReadAsync<ReceiptResponse>(HttpStatusCode.Created)));
        Assert.Single(receipts.Select(r => r.Reference).Distinct());
        Assert.Equal(7, responses.Count(r => r.Headers.Contains("Idempotency-Replayed")));
        Assert.Equal(90, await api.BalanceAsync(account));
    }

    [Fact]
    public async Task AKey_CannotBeReusedForADifferentPayment()
    {
        var (client, account) = await api.NewCustomerAsync(100);
        await client.WithdrawAsync(account, 10, key: "reused-key");

        await (await client.WithdrawAsync(account, 11, key: "reused-key"))
            .AssertProblemAsync(HttpStatusCode.UnprocessableEntity, "idempotencyKeyReused");
        await (await client.TransferAsync(account, "0000000000", 10, key: "reused-key"))
            .AssertProblemAsync(HttpStatusCode.UnprocessableEntity, "idempotencyKeyReused");
        Assert.Equal(90, await api.BalanceAsync(account));
    }

    [Fact]
    public async Task AFailedPayment_CanBeRetriedWithTheSameKey()
    {
        var (client, account) = await api.NewCustomerAsync(5);
        await (await client.WithdrawAsync(account, 10, key: "retry-key")).AssertProblemAsync(HttpStatusCode.UnprocessableEntity);

        await api.FundAsync(account, 5);

        Assert.Equal(HttpStatusCode.Created, (await client.WithdrawAsync(account, 10, key: "retry-key")).StatusCode);
    }

    [Fact]
    public async Task TwoCustomers_CanUseTheSameKey()
    {
        var (ada, adaAccount) = await api.NewCustomerAsync(100);
        var (bola, bolaAccount) = await api.NewCustomerAsync(100);

        await ada.WithdrawAsync(adaAccount, 10, key: "shared-key");
        var second = await bola.WithdrawAsync(bolaAccount, 10, key: "shared-key");

        Assert.False(second.Headers.Contains("Idempotency-Replayed"));
        Assert.Equal((90m, 90m), (await api.BalanceAsync(adaAccount), await api.BalanceAsync(bolaAccount)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("short")]
    [InlineData("has spaces in it")]
    public async Task AKey_IsRequired_AndMustBeWellFormed(string? key)
    {
        var (client, account) = await api.NewCustomerAsync(100);
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/withdrawals")
        {
            Content = JsonContent.Create(new { accountId = account.Id, amount = 10, currency = "NGN", pin = BankApi.Pin })
        };
        if (key != null) request.Headers.Add("Idempotency-Key", key);

        await (await client.Http.SendAsync(request)).AssertProblemAsync(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task SimultaneousPayments_CannotSpendTheSameMoneyTwice()
    {
        var (client, account) = await api.NewCustomerAsync(50);
        var (_, destination) = await api.NewCustomerAsync();

        var responses = await Task.WhenAll(Enumerable.Range(0, 20).Select(i => i % 2 == 0
            ? client.WithdrawAsync(account, 10)
            : client.TransferAsync(account, destination.Number, 10)));

        Assert.Equal(5, responses.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.Equal(15, responses.Count(r => r.StatusCode == HttpStatusCode.UnprocessableEntity));
        Assert.Equal(0, await api.BalanceAsync(account));
    }

    // Checking a PIN takes long enough to space one customer's payments out. Staff operations have
    // no PIN, so these really do reach the account at the same moment.
    [Fact]
    public async Task SimultaneousStaffOperations_WaitTheirTurn_AndNeverOverdraw()
    {
        var (client, account) = await api.NewCustomerAsync();
        var staff = await api.OperatorAsync();

        var deposits = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => staff.DepositAsync(account.Number, 10)));
        var receipts = await Task.WhenAll(deposits.Select(r => r.ReadAsync<ReceiptResponse>(HttpStatusCode.Created)));
        Assert.Equal(120, await api.BalanceAsync(account));
        await client.WithdrawAsync(account, 70);

        var reversals = await Task.WhenAll(receipts.Select(r => staff.ReverseAsync(r.Reference)));

        Assert.Equal(5, reversals.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.Equal(7, reversals.Count(r => r.StatusCode == HttpStatusCode.UnprocessableEntity));
        Assert.Equal(0, await api.BalanceAsync(account));
    }

    [Fact]
    public async Task OpposingTransfers_DoNotDeadlock_AndConserveMoney()
    {
        var (ada, adaAccount) = await api.NewCustomerAsync(1000);
        var (bola, bolaAccount) = await api.NewCustomerAsync(1000);

        var responses = await Task.WhenAll(Enumerable.Range(0, 30).Select(i => i % 2 == 0
            ? ada.TransferAsync(adaAccount, bolaAccount.Number, 7)
            : bola.TransferAsync(bolaAccount, adaAccount.Number, 3)));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.Created, r.StatusCode));
        Assert.Equal((1000m - 15 * 7 + 15 * 3, 1000m + 15 * 7 - 15 * 3),
            (await api.BalanceAsync(adaAccount), await api.BalanceAsync(bolaAccount)));
    }

    [Fact]
    public async Task ACustomer_CannotPassTheAccountLimit_WithSimultaneousRequests()
    {
        var client = await api.NewUserAsync(withPin: false);
        var responses = await Task.WhenAll(Enumerable.Range(0, 14).Select(_ =>
            client.Http.PostAsJsonAsync("/api/v1/accounts", new { name = "One more", type = "savings", currency = "NGN" })));

        Assert.Equal(10, responses.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.Equal(4, responses.Count(r => r.StatusCode == HttpStatusCode.Conflict));
    }
}
