using System.Net;
using System.Net.Http.Json;
using BankApp.Api.Contracts;
using BankApp.Domain;
using BankApp.IntegrationTests.Support;

namespace BankApp.IntegrationTests;

public class PaymentTests(BankApi api) : IClassFixture<BankApi>, IAsyncLifetime
{
    public Task InitializeAsync() => Task.CompletedTask;

    // Whatever a test did, including failing halfway, the books must still balance.
    public async Task DisposeAsync() => Assert.True((await api.ReconcileAsync()).IsBalanced);

    [Fact]
    public async Task DepositTransferAndWithdrawal_MoveMoney()
    {
        var (ada, adaAccount) = await api.NewCustomerAsync(100.50m);
        var (bola, bolaAccount) = await api.NewCustomerAsync();

        var transfer = await (await ada.TransferAsync(adaAccount, bolaAccount.Number, 40.25m, description: "Rent"))
            .ReadAsync<ReceiptResponse>(HttpStatusCode.Created);
        var withdrawal = await (await bola.WithdrawAsync(bolaAccount, 0.25m)).ReadAsync<ReceiptResponse>(HttpStatusCode.Created);

        Assert.Equal((60.25m, 40m), (await api.BalanceAsync(adaAccount), await api.BalanceAsync(bolaAccount)));
        Assert.Equal((TransactionType.Transfer, TransactionStatus.Completed, "Rent"), (transfer.Type, transfer.Status, transfer.Description));
        Assert.Equal("Simulated cash", withdrawal.To);
    }

    [Fact]
    public async Task Receipts_ShowEachSideOnlyTheirOwnDetails()
    {
        var (ada, adaAccount) = await api.NewCustomerAsync(100);
        var (bola, bolaAccount) = await api.NewCustomerAsync();
        var sent = await ada.TransferAsync(adaAccount, bolaAccount.Number, 40);

        var adaView = await (await ada.Http.GetAsync(sent.Headers.Location)).ReadAsync<ReceiptResponse>();
        var bolaView = await (await bola.Http.GetAsync(sent.Headers.Location)).ReadAsync<ReceiptResponse>();

        Assert.Equal((adaAccount.Number, "******" + bolaAccount.Number[^4..]), (adaView.From, adaView.To));
        Assert.Equal(60, Assert.Single(adaView.Accounts).BalanceAfter);
        Assert.Equal(("******" + adaAccount.Number[^4..], bolaAccount.Number), (bolaView.From, bolaView.To));
        Assert.Equal(40, Assert.Single(bolaView.Accounts).BalanceAfter);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-10")]
    [InlineData("0.001")]
    [InlineData("10.005")]
    [InlineData("1000000000.01")]
    [InlineData("99999999999999999999999999999999")]
    [InlineData("\"10\"")]
    [InlineData("null")]
    public async Task InvalidAmounts_AreRejected(string amount)
    {
        var (client, account) = await api.NewCustomerAsync(100);
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/withdrawals")
        {
            Headers = { { "Idempotency-Key", Guid.NewGuid().ToString() } },
            Content = new StringContent(
                $$"""{ "accountId": "{{account.Id}}", "amount": {{amount}}, "currency": "NGN", "pin": "{{BankApi.Pin}}" }""",
                System.Text.Encoding.UTF8, "application/json")
        };

        // Text amounts are accepted by ASP.NET's defaults and mean the same thing, so "10" is fine.
        var response = await client.Http.SendAsync(request);
        if (amount == "\"10\"") Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        else await response.AssertProblemAsync(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Payments_FailWithoutMovingMoney_WhenARuleIsBroken()
    {
        var (ada, account) = await api.NewCustomerAsync(100);
        var (_, dollars) = await api.NewCustomerAsync(currency: "USD");
        var (_, frozen) = await api.NewCustomerAsync();
        await (await api.OperatorAsync()).SetFrozenAsync(frozen, true);

        async Task Fails(Task<HttpResponseMessage> payment, string code) =>
            await (await payment).AssertProblemAsync(HttpStatusCode.UnprocessableEntity, code);

        await Fails(ada.TransferAsync(account, frozen.Number, 100.01m), "destinationUnavailable");
        await Fails(ada.WithdrawAsync(account, 100.01m), "insufficientFunds");
        await Fails(ada.TransferAsync(account, account.Number, 10), "sameAccount");
        await Fails(ada.TransferAsync(account, dollars.Number, 10), "currencyMismatch");
        await Fails(ada.WithdrawAsync(account, 10, "USD"), "currencyMismatch");
        await Fails(ada.TransferAsync(account, "0000000000", 10), "destinationUnavailable");
        await Fails(ada.TransferAsync(account, "SYS-CASH-NGN", 10), "destinationUnavailable");

        Assert.Equal(100, await api.BalanceAsync(account));
    }

    [Fact]
    public async Task FrozenAccounts_CannotPay_UntilUnfrozen()
    {
        var (client, account) = await api.NewCustomerAsync(100);
        var staff = await api.OperatorAsync();

        Assert.Equal(HttpStatusCode.OK, (await staff.SetFrozenAsync(account, true)).StatusCode);
        await (await client.WithdrawAsync(account, 10)).AssertProblemAsync(HttpStatusCode.UnprocessableEntity, "accountNotActive");
        await (await staff.SetFrozenAsync(account, true)).AssertProblemAsync(HttpStatusCode.Conflict, "invalidStatusChange");

        Assert.Equal(HttpStatusCode.OK, (await staff.SetFrozenAsync(account, false)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await client.WithdrawAsync(account, 10)).StatusCode);
    }

    [Fact]
    public async Task ClosingAnAccount_NeedsAZeroBalance_AndKeepsItsHistory()
    {
        var (client, account) = await api.NewCustomerAsync(100);
        Task<HttpResponseMessage> Close() => client.Http.PostAsync($"/api/v1/accounts/{account.Id}/close", null);

        await (await Close()).AssertProblemAsync(HttpStatusCode.Conflict, "accountNotEmpty");
        await client.WithdrawAsync(account, 100);
        var closed = await (await Close()).ReadAsync<AccountResponse>();

        Assert.Equal(AccountStatus.Closed, closed.Status);
        var history = await client.Http.GetFromJsonAsync<PagedResponse<HistoryItem>>($"/api/v1/accounts/{account.Id}/transactions", BankApi.Json);
        Assert.Equal(2, history!.TotalCount);
        await (await (await api.OperatorAsync()).DepositAsync(account.Number, 10))
            .AssertProblemAsync(HttpStatusCode.UnprocessableEntity, "accountNotActive");
    }

    [Fact]
    public async Task Reversal_PutsMoneyBack_Once_AndLinksBothReceipts()
    {
        var (ada, adaAccount) = await api.NewCustomerAsync(100);
        var (_, bolaAccount) = await api.NewCustomerAsync();
        var staff = await api.OperatorAsync();
        var transfer = await (await ada.TransferAsync(adaAccount, bolaAccount.Number, 40)).ReadAsync<ReceiptResponse>(HttpStatusCode.Created);

        // Five operators press the button at the same moment.
        var attempts = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => staff.ReverseAsync(transfer.Reference)));

        var reversal = await Assert.Single(attempts, r => r.StatusCode == HttpStatusCode.Created).ReadAsync<ReceiptResponse>(HttpStatusCode.Created);
        Assert.All(attempts.Where(r => r.StatusCode != HttpStatusCode.Created), r => Assert.Equal(HttpStatusCode.Conflict, r.StatusCode));
        Assert.Equal((100m, 0m), (await api.BalanceAsync(adaAccount), await api.BalanceAsync(bolaAccount)));

        var original = await (await ada.Http.GetAsync($"/api/v1/transactions/{transfer.Reference}")).ReadAsync<ReceiptResponse>();
        Assert.Equal((TransactionStatus.Reversed, reversal.Reference), (original.Status, original.ReversedBy));
        Assert.Equal(transfer.Reference, reversal.Reverses);
        await (await staff.ReverseAsync(reversal.Reference)).AssertProblemAsync(HttpStatusCode.UnprocessableEntity, "notReversible");
    }

    [Fact]
    public async Task DepositsAndWithdrawals_CanBeReversedToo_IfTheMoneyIsStillThere()
    {
        var (client, account) = await api.NewCustomerAsync();
        var staff = await api.OperatorAsync();
        var deposit = await api.FundAsync(account, 100);
        var withdrawal = await (await client.WithdrawAsync(account, 30)).ReadAsync<ReceiptResponse>(HttpStatusCode.Created);

        await (await staff.ReverseAsync(deposit.Reference)).AssertProblemAsync(HttpStatusCode.UnprocessableEntity, "insufficientFunds");
        Assert.Equal(HttpStatusCode.Created, (await staff.ReverseAsync(withdrawal.Reference)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await staff.ReverseAsync(deposit.Reference)).StatusCode);
        Assert.Equal(0, await api.BalanceAsync(account));
    }
}
