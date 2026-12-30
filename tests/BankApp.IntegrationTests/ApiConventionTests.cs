using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BankApp.IntegrationTests.Support;

namespace BankApp.IntegrationTests;

public class ApiConventionTests(BankApi api) : IClassFixture<BankApi>
{
    [Theory]
    [InlineData("/health/live")]
    [InlineData("/health/ready")]
    public async Task HealthChecks_NeedNoLogin(string url) => Assert.Equal("Healthy", await api.CreateClient().GetStringAsync(url));

    [Fact]
    public async Task OpenApi_DescribesTheBearerTokenAndIdempotencyKey()
    {
        var document = await api.CreateClient().GetFromJsonAsync<JsonElement>("/openapi/v1.json");

        var scheme = document.GetProperty("components").GetProperty("securitySchemes").GetProperty("Bearer");
        Assert.Equal(("http", "bearer"), (scheme.GetProperty("type").GetString(), scheme.GetProperty("scheme").GetString()));

        var paths = document.GetProperty("paths");
        var transfer = paths.GetProperty("/api/v1/transfers").GetProperty("post");
        Assert.Equal(1, transfer.GetProperty("security").GetArrayLength());
        Assert.True(transfer.GetProperty("security")[0].TryGetProperty("Bearer", out _));
        Assert.Contains(transfer.GetProperty("parameters").EnumerateArray(), p =>
            p.GetProperty("name").GetString() == "Idempotency-Key" && p.GetProperty("required").GetBoolean());
        Assert.False(paths.GetProperty("/api/v1/auth/login").GetProperty("post").TryGetProperty("security", out _));
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("{}")]
    [InlineData("""{ "email": null, "password": null }""")]
    public async Task UnreadableRequests_GetProblemDetails(string body) =>
        await (await api.CreateClient().PostAsync("/api/v1/auth/login",
            new StringContent(body, System.Text.Encoding.UTF8, "application/json"))).AssertProblemAsync(HttpStatusCode.BadRequest);

    [Theory]
    [InlineData("""{ "name": "a\u0000b", "type": "savings", "currency": "NGN" }""")]
    [InlineData("""{ "name": "a\ud800b", "type": "savings", "currency": "NGN" }""")]
    public async Task TextTheDatabaseCannotStore_IsABadRequest(string body)
    {
        var client = await api.NewUserAsync(withPin: false);
        await (await client.Http.PostAsync("/api/v1/accounts", new StringContent(body, System.Text.Encoding.UTF8, "application/json")))
            .AssertProblemAsync(HttpStatusCode.BadRequest);

        var account = await client.OpenAccountAsync();
        await (await client.Http.GetAsync($"/api/v1/accounts/{account.Id}/transactions?search=a%00b")).AssertProblemAsync(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Enums_AreReadableText()
    {
        var client = await api.NewUserAsync(withPin: false);
        await client.OpenAccountAsync();
        var body = await client.Http.GetStringAsync("/api/v1/accounts");
        Assert.Contains("\"type\":\"current\",\"currency\":\"NGN\"", body);
        Assert.Contains("\"NGN\"", await client.Http.GetStringAsync("/openapi/v1.json"));
    }

    [Fact]
    public async Task SwaggerUi_OpensWithoutALogin_InDevelopment() =>
        Assert.Equal(HttpStatusCode.OK, (await api.CreateClient().GetAsync("/swagger/index.html")).StatusCode);

    [Fact]
    public async Task CorrelationIds_AreEchoed_UnlessTheyLookUnsafe()
    {
        async Task<string> Send(string id)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, "/health/live");
            request.Headers.TryAddWithoutValidation("X-Correlation-ID", id);
            return (await api.CreateClient().SendAsync(request)).Headers.GetValues("X-Correlation-ID").Single();
        }

        Assert.Equal("my-request-42", await Send("my-request-42"));
        Assert.NotEqual("fake log line {}", await Send("fake log line {}"));
    }

    [Fact]
    public async Task Responses_AreNotCached()
    {
        var response = await api.CreateClient().GetAsync("/api/v1/me");
        Assert.True(response.Headers.CacheControl!.NoStore);
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
    }
}

public class LimitedBankApi : BankApi
{
    protected override Dictionary<string, string> Settings => new() { ["RateLimits:AuthPerMinute"] = "3" };
}

public class RateLimitTests(LimitedBankApi api) : IClassFixture<LimitedBankApi>
{
    [Fact]
    public async Task TooManyLogins_AreSlowedDown_ButLogoutStillWorks()
    {
        var client = await api.NewUserAsync(withPin: false); // Registering and logging in use up two of the three.
        var http = api.CreateClient();
        Task<HttpResponseMessage> Login() => http.PostAsJsonAsync("/api/v1/auth/login", new { email = "a@example.test", password = "whatever" });

        Assert.Equal(HttpStatusCode.Unauthorized, (await Login()).StatusCode);

        var limited = await Login();
        await limited.AssertProblemAsync(HttpStatusCode.TooManyRequests, "rateLimited");
        Assert.True(limited.Headers.RetryAfter!.Delta > TimeSpan.Zero);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/health/live")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.Http.PostAsync("/api/v1/auth/logout", null)).StatusCode);
    }
}
