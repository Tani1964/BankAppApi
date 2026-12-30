using System.Data.Common;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using BankApp.Api.Application;
using BankApp.Api.Contracts;
using BankApp.Api.Infrastructure;
using BankApp.Api.Infrastructure.Identity;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace BankApp.IntegrationTests.Support;

/// <summary>The real application, over HTTP, against its own real PostgreSQL database.</summary>
public class BankApi : WebApplicationFactory<Program>, IAsyncLifetime
{
    public const string JwtKey = "integration-test-signing-key-0123456789";
    public const string Password = "a long test password";
    public const string Pin = "482913";

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    private string _connectionString = "";

    public TestClock Clock { get; } = new();
    public DatabaseProbe Probe { get; } = new();

    protected virtual Dictionary<string, string> Settings => new()
    {
        ["RateLimits:AuthPerMinute"] = "100000",
        ["RateLimits:PaymentsPerMinute"] = "100000",
        ["RateLimits:GeneralPerMinute"] = "100000"
    };

    public async Task InitializeAsync()
    {
        _connectionString = await PostgresServer.CreateDatabaseAsync();
        await InDatabaseAsync(db => db.Database.MigrateAsync());
    }

    Task IAsyncLifetime.DisposeAsync() => DisposeAsync().AsTask();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("Database:PrepareOnStartup", "false");
        builder.UseSetting("ConnectionStrings:Bank", _connectionString);
        builder.UseSetting("Jwt:Key", JwtKey);
        builder.UseSetting("Pin:Pepper", "integration-test-pepper-0123456789abcdef");
        builder.UseSetting("Logging:LogLevel:Default", "Warning");
        foreach (var (key, value) in Settings) builder.UseSetting(key, value);
        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<TimeProvider>(Clock);
            services.ConfigureDbContext<BankDbContext>(options => options.AddInterceptors(Probe, Probe.Transactions));
        });
    }

    public async Task InDatabaseAsync(Func<BankDbContext, Task> action)
    {
        await using var scope = Services.CreateAsyncScope();
        await action(scope.ServiceProvider.GetRequiredService<BankDbContext>());
    }

    public async Task<T> FromDatabaseAsync<T>(Func<BankDbContext, Task<T>> query)
    {
        await using var scope = Services.CreateAsyncScope();
        return await query(scope.ServiceProvider.GetRequiredService<BankDbContext>());
    }

    public async Task<ReconciliationReport> ReconcileAsync()
    {
        await using var scope = Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IReconciliationService>().RunAsync(default);
    }

    /// <summary>A new, logged-in person. Every test makes its own, so tests can't affect each other.</summary>
    public async Task<BankClient> NewUserAsync(string? role = null, bool withPin = true)
    {
        var email = $"{Guid.NewGuid():N}@example.test";
        var http = CreateClient();
        var user = await (await http.PostAsJsonAsync("/api/v1/auth/register",
            new { firstName = "Test", lastName = "Person", email, password = Password })).ReadAsync<UserResponse>(HttpStatusCode.Created);
        if (role != null)
        {
            await using var scope = Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IAdminService>().SetRoleAsync(null, user.Id, role, true, default);
        }

        var client = new BankClient(http, user.Id, email);
        await client.LoginAsync();
        if (withPin)
        {
            (await http.PostAsJsonAsync("/api/v1/me/pin", new { pin = Pin, password = Password })).EnsureSuccessStatusCode();
        }

        return client;
    }

    /// <summary>A new customer with one account holding the given amount.</summary>
    public async Task<(BankClient Client, AccountResponse Account)> NewCustomerAsync(decimal balance = 0, string currency = "NGN")
    {
        var client = await NewUserAsync();
        var account = await client.OpenAccountAsync(currency: currency);
        if (balance > 0) await FundAsync(account, balance);
        return (client, account);
    }

    private BankClient? _operator;

    public async Task<BankClient> OperatorAsync() => _operator ??= await NewUserAsync(Roles.Operator, withPin: false);

    public async Task<ReceiptResponse> FundAsync(AccountResponse account, decimal amount) =>
        await (await (await OperatorAsync()).DepositAsync(account.Number, amount, account.Currency.ToString()))
            .ReadAsync<ReceiptResponse>(HttpStatusCode.Created);

    public Task<decimal> BalanceAsync(AccountResponse account) =>
        FromDatabaseAsync(db => db.Accounts.Where(a => a.Id == account.Id).Select(a => a.Balance).SingleAsync());
}

public class TestClock : TimeProvider
{
    private TimeSpan _ahead;

    public override DateTimeOffset GetUtcNow() => System.GetUtcNow() + _ahead;

    public void Advance(TimeSpan by) => _ahead += by;
}

/// <summary>Counts SQL commands, and can make the database fail at the last moment.</summary>
public class DatabaseProbe : DbCommandInterceptor
{
    private int _commands;

    public int Commands => _commands;
    public CommitFailure Transactions { get; } = new();

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken ct = default)
    {
        Interlocked.Increment(ref _commands);
        return new(result);
    }

    public class CommitFailure : DbTransactionInterceptor
    {
        /// <summary>When set, every commit that would record a payment fails.</summary>
        public volatile bool FailPayments;

        public override ValueTask<InterceptionResult> TransactionCommittingAsync(
            DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken ct = default) =>
            FailPayments && eventData.Context!.ChangeTracker.Entries<Domain.LedgerTransaction>().Any()
                ? throw new InvalidOperationException("Simulated crash with secret-detail")
                : new(result);
    }
}

public static class HttpExtensions
{
    public static async Task<T> ReadAsync<T>(this HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"Expected {expected}, got {response.StatusCode}: {body}");
        return JsonSerializer.Deserialize<T>(body, BankApi.Json)!;
    }

    /// <summary>Checks for a ProblemDetails response with this status and, optionally, this error code.</summary>
    public static async Task AssertProblemAsync(this HttpResponseMessage response, HttpStatusCode status, string? code = null)
    {
        var problem = await response.ReadAsync<JsonElement>(status);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal((int)status, problem.GetProperty("status").GetInt32());
        Assert.True(problem.TryGetProperty("correlationId", out _));
        if (code != null) Assert.Equal(code, problem.GetProperty("code").GetString());
    }
}

/// <summary>A person using the API.</summary>
public class BankClient(HttpClient http, Guid userId, string email)
{
    public HttpClient Http { get; } = http;
    public Guid UserId { get; } = userId;
    public string Email { get; } = email;
    public string RefreshToken { get; private set; } = "";

    public async Task LoginAsync(string password = BankApi.Password)
    {
        Http.DefaultRequestHeaders.Authorization = null;
        Use(await (await Http.PostAsJsonAsync("/api/v1/auth/login", new { email = Email, password })).ReadAsync<TokenResponse>());
    }

    public void Use(TokenResponse tokens)
    {
        RefreshToken = tokens.RefreshToken;
        Http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
    }

    public async Task<AccountResponse> OpenAccountAsync(string type = "current", string currency = "NGN") =>
        await (await Http.PostAsJsonAsync("/api/v1/accounts", new { name = "Everyday", type, currency }))
            .ReadAsync<AccountResponse>(HttpStatusCode.Created);

    public Task<HttpResponseMessage> PostAsync(string url, object body, string? key = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        request.Headers.Add("Idempotency-Key", key ?? Guid.NewGuid().ToString());
        return Http.SendAsync(request);
    }

    public Task<HttpResponseMessage> TransferAsync(
        AccountResponse from, string to, decimal amount, string currency = "NGN", string pin = BankApi.Pin,
        string? key = null, string? description = null) =>
        PostAsync("/api/v1/transfers",
            new { sourceAccountId = from.Id, destinationAccountNumber = to, amount, currency, pin, description }, key);

    public Task<HttpResponseMessage> WithdrawAsync(
        AccountResponse from, decimal amount, string currency = "NGN", string pin = BankApi.Pin, string? key = null) =>
        PostAsync("/api/v1/withdrawals", new { accountId = from.Id, amount, currency, pin }, key);

    public Task<HttpResponseMessage> DepositAsync(string number, decimal amount, string currency = "NGN", string? key = null) =>
        PostAsync("/api/v1/operations/deposits", new { accountNumber = number, amount, currency }, key);

    public Task<HttpResponseMessage> ReverseAsync(string reference, string? key = null) =>
        PostAsync($"/api/v1/operations/transactions/{reference}/reversal", new { reason = "Sent by mistake" }, key);

    public Task<HttpResponseMessage> SetFrozenAsync(AccountResponse account, bool frozen) =>
        Http.PostAsJsonAsync($"/api/v1/operations/accounts/{account.Id}/{(frozen ? "freeze" : "unfreeze")}", new { reason = "Suspicious activity" });
}
