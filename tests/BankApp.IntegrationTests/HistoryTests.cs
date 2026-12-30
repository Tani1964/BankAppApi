using System.Net;
using System.Net.Http.Json;
using BankApp.Api.Contracts;
using BankApp.Domain;
using BankApp.IntegrationTests.Support;

namespace BankApp.IntegrationTests;

public class HistoryTests(BankApi api) : IClassFixture<BankApi>, IAsyncLifetime
{
    private BankClient _client = null!;
    private AccountResponse _account = null!;

    public async Task InitializeAsync()
    {
        (_client, _account) = await api.NewCustomerAsync(1000);
        var (_, other) = await api.NewCustomerAsync();
        foreach (var (amount, description) in new[] { (30m, "Rent for May"), (10m, "100% cotton"), (20m, "Lunch_club") })
        {
            await _client.TransferAsync(_account, other.Number, amount, description: description);
        }
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<PagedResponse<HistoryItem>> Get(string query = "") =>
        (await _client.Http.GetFromJsonAsync<PagedResponse<HistoryItem>>($"/api/v1/accounts/{_account.Id}/transactions?{query}", BankApi.Json))!;

    [Fact]
    public async Task Pages_CoverEverythingOnce_NewestFirst()
    {
        var first = await Get("pageSize=3&page=1");
        var second = await Get("pageSize=3&page=2");

        Assert.Equal((4, 2), (first.TotalCount, first.TotalPages));
        Assert.Equal([20m, 10m, 30m, 1000m], first.Items.Concat(second.Items).Select(i => i.Amount));
        Assert.Equal([940m, 960m, 970m, 1000m], first.Items.Concat(second.Items).Select(i => i.BalanceAfter));
        Assert.Equal("Simulated cash", second.Items.Single().Counterparty);
    }

    [Theory]
    [InlineData("type=deposit", "1000")]
    [InlineData("direction=debit&sort=largest", "30,20,10")]
    [InlineData("sort=smallest&minAmount=20&maxAmount=30", "20,30")]
    [InlineData("search=rent", "30")]
    [InlineData("search=%25", "10")] // A literal %, not "match anything".
    [InlineData("search=_", "20")]
    [InlineData("search='; DROP TABLE \"Accounts\"; --", "")]
    [InlineData("status=reversed", "")]
    [InlineData("to=2020-01-01T00:00:00Z", "")]
    [InlineData("from=2020-01-01T00:00:00%2B01:00&sort=oldest", "1000,30,10,20")]
    public async Task Filters_FindTheRightTransactions(string query, string amounts) =>
        Assert.Equal(amounts, string.Join(',', (await Get(query)).Items.Select(i => i.Amount.ToString("0"))));

    [Theory]
    [InlineData("page=0")]
    [InlineData("pageSize=101")]
    [InlineData("type=gift")]
    [InlineData("sort=balance")]
    public async Task BadQueries_AreRejected(string query) =>
        await (await _client.Http.GetAsync($"/api/v1/accounts/{_account.Id}/transactions?{query}")).AssertProblemAsync(HttpStatusCode.BadRequest);

    [Fact]
    public async Task History_UsesTheSameNumberOfQueries_HoweverManyRows()
    {
        async Task<int> Queries(string query)
        {
            var before = api.Probe.Commands;
            await Get(query);
            return api.Probe.Commands - before;
        }

        Assert.Equal(await Queries("pageSize=1"), await Queries("pageSize=100"));
    }

    [Fact]
    public async Task AReversedTransaction_IsShownAsReversed()
    {
        var latest = (await Get()).Items[0];
        await (await api.OperatorAsync()).ReverseAsync(latest.Reference);

        var history = await Get();

        Assert.Equal(TransactionType.Reversal, history.Items[0].Type);
        Assert.Equal((latest.Reference, TransactionStatus.Reversed), (history.Items[1].Reference, history.Items[1].Status));
    }
}
