using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using BankApp.Api.Contracts;
using BankApp.IntegrationTests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace BankApp.IntegrationTests;

public class AuthTests(BankApi api) : IClassFixture<BankApi>
{
    private static object Registration(string email, string password = BankApi.Password) =>
        new { firstName = "Ada", lastName = "Example", email, password };

    [Fact]
    public async Task ANewCustomer_CanLogIn_AndSeeOnlySafeDetails()
    {
        var client = await api.NewUserAsync();

        var body = await client.Http.GetStringAsync("/api/v1/me");

        Assert.Contains(client.Email, body);
        Assert.Contains("\"hasPin\":true", body);
        Assert.DoesNotContain("hash", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("stamp", body, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("not-an-email", BankApi.Password)]
    [InlineData("short@example.test", "too short")]
    [InlineData("repeated@example.test", "aaaaaaaaaaaaaa")]
    public async Task Registration_RejectsBadDetails(string email, string password) =>
        await (await api.CreateClient().PostAsJsonAsync("/api/v1/auth/register", Registration(email, password)))
            .AssertProblemAsync(HttpStatusCode.BadRequest);

    [Fact]
    public async Task EmailsWithApostrophes_AreFine() =>
        Assert.Equal(HttpStatusCode.Created, (await api.CreateClient()
            .PostAsJsonAsync("/api/v1/auth/register", Registration($"o'brien-{Guid.NewGuid():N}@example.test"))).StatusCode);

    [Fact]
    public async Task ChangingThePassword_LeavesNoSessionFromALoginInProgress()
    {
        for (var round = 0; round < 8; round++)
        {
            var client = await api.NewUserAsync(withPin: false);
            var logins = Enumerable.Range(0, 6).Select(async i =>
            {
                await Task.Delay(i * 15);
                return await api.CreateClient().PostAsJsonAsync("/api/v1/auth/login", new { email = client.Email, password = BankApi.Password });
            }).ToList();
            var change = await client.Http.PostAsJsonAsync("/api/v1/auth/password",
                new { currentPassword = BankApi.Password, newPassword = "another long password" });
            await Task.WhenAll(logins);

            Assert.Equal(HttpStatusCode.NoContent, change.StatusCode);
            Assert.Equal(0, await api.FromDatabaseAsync(db => db.Sessions.CountAsync(s => s.UserId == client.UserId && s.RevokedAt == null)));
        }
    }

    [Fact]
    public async Task OneEmail_GetsOneAccount_EvenWithSimultaneousRequests()
    {
        var name = Guid.NewGuid().ToString("N");
        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => api.CreateClient()
            .PostAsJsonAsync("/api/v1/auth/register", Registration(i % 2 == 0 ? $"{name}@example.test" : $"{name.ToUpper()}@Example.test"))));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
        Assert.Equal(5, responses.Count(r => r.StatusCode == HttpStatusCode.Conflict));
    }

    [Fact]
    public async Task WrongPassword_AndUnknownEmail_LookTheSame()
    {
        var client = await api.NewUserAsync();
        var http = api.CreateClient();

        var wrong = await http.PostAsJsonAsync("/api/v1/auth/login", new { email = client.Email, password = "not the password" });
        var unknown = await http.PostAsJsonAsync("/api/v1/auth/login", new { email = "nobody@example.test", password = "not the password" });

        await wrong.AssertProblemAsync(HttpStatusCode.Unauthorized, "credentialsInvalid");
        await unknown.AssertProblemAsync(HttpStatusCode.Unauthorized, "credentialsInvalid");
        static async Task<string?> Detail(HttpResponseMessage r) => (await r.Content.ReadFromJsonAsync<Microsoft.AspNetCore.Mvc.ProblemDetails>())!.Detail;
        Assert.Equal(await Detail(wrong), await Detail(unknown));
    }

    [Fact]
    public async Task ManyGuessesAtOnce_LockTheLogin()
    {
        var client = await api.NewUserAsync();
        await Task.WhenAll(Enumerable.Range(0, 10).Select(i => api.CreateClient()
            .PostAsJsonAsync("/api/v1/auth/login", new { email = client.Email, password = $"wrong guess {i}" })));

        var right = await api.CreateClient().PostAsJsonAsync("/api/v1/auth/login", new { email = client.Email, password = BankApi.Password });

        await right.AssertProblemAsync(HttpStatusCode.Unauthorized, "credentialsInvalid");
    }

    private Task<HttpResponseMessage> Refresh(string token) =>
        api.CreateClient().PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = token });

    [Fact]
    public async Task RefreshTokens_WorkOnce_AndReuseEndsTheSession()
    {
        var client = await api.NewUserAsync();
        var stolen = client.RefreshToken;

        client.Use(await (await Refresh(stolen)).ReadAsync<TokenResponse>());
        Assert.Equal(HttpStatusCode.OK, (await client.Http.GetAsync("/api/v1/me")).StatusCode);

        await (await Refresh(stolen)).AssertProblemAsync(HttpStatusCode.Unauthorized, "sessionInvalid");

        // The genuine user is logged out as well: we can't tell which of the two was the thief.
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.Http.GetAsync("/api/v1/me")).StatusCode);
        await (await Refresh(client.RefreshToken)).AssertProblemAsync(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Logout_StopsTheAccessTokenImmediately_OnThatDeviceOnly()
    {
        var phone = await api.NewUserAsync();
        var laptop = new BankClient(api.CreateClient(), phone.UserId, phone.Email);
        await laptop.LoginAsync();

        Assert.Equal(HttpStatusCode.NoContent, (await phone.Http.PostAsync("/api/v1/auth/logout", null)).StatusCode);

        await (await phone.Http.GetAsync("/api/v1/me")).AssertProblemAsync(HttpStatusCode.Unauthorized);
        Assert.Equal(HttpStatusCode.OK, (await laptop.Http.GetAsync("/api/v1/me")).StatusCode);
    }

    [Theory]
    [InlineData("/api/v1/auth/logout-all")]
    [InlineData("/api/v1/auth/password")]
    public async Task LogoutAll_AndChangingPassword_EndEverySession(string url)
    {
        var phone = await api.NewUserAsync();
        var laptop = new BankClient(api.CreateClient(), phone.UserId, phone.Email);
        await laptop.LoginAsync();

        var response = await phone.Http.PostAsJsonAsync(url, new { currentPassword = BankApi.Password, newPassword = "another long password" });
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await phone.Http.GetAsync("/api/v1/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await laptop.Http.GetAsync("/api/v1/me")).StatusCode);
        await laptop.LoginAsync(url.EndsWith("password") ? "another long password" : BankApi.Password);
    }

    [Fact]
    public async Task ForgedAndExpiredTokens_AreRejected()
    {
        var client = await api.NewUserAsync();
        var genuine = new JsonWebToken(client.Http.DefaultRequestHeaders.Authorization!.Parameter);

        async Task<HttpStatusCode> Try(string key, TimeSpan expiresIn, string? sid = null)
        {
            var expires = DateTime.UtcNow + expiresIn;
            var http = api.CreateClient();
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
                new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
                {
                    Issuer = "bankapp",
                    Audience = "bankapp-api",
                    IssuedAt = expires.AddHours(-1),
                    NotBefore = expires.AddHours(-1),
                    Expires = expires,
                    Claims = new Dictionary<string, object>
                    {
                        ["sub"] = genuine.Subject,
                        ["sid"] = sid ?? genuine.GetClaim("sid").Value
                    },
                    SigningCredentials = new(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key)), SecurityAlgorithms.HmacSha256)
                }));
            return (await http.GetAsync("/api/v1/me")).StatusCode;
        }

        // The first one is accepted, which shows the others fail for the reason they should.
        Assert.Equal(HttpStatusCode.OK, await Try(BankApi.JwtKey, TimeSpan.FromMinutes(5)));
        Assert.Equal(HttpStatusCode.Unauthorized, await Try("some-other-key-that-is-long-enough-too", TimeSpan.FromMinutes(5)));
        Assert.Equal(HttpStatusCode.Unauthorized, await Try(BankApi.JwtKey, TimeSpan.FromMinutes(-5)));
        Assert.Equal(HttpStatusCode.Unauthorized, await Try(BankApi.JwtKey, TimeSpan.FromMinutes(5), Guid.NewGuid().ToString()));
    }

    [Fact]
    public async Task Secrets_AreStoredOnlyAsHashes()
    {
        var client = await api.NewUserAsync();
        await api.InDatabaseAsync(async db =>
        {
            var user = await db.Users.SingleAsync(u => u.Id == client.UserId);
            var pin = await db.Pins.SingleAsync(p => p.UserId == client.UserId);
            Assert.DoesNotContain(BankApi.Password, user.PasswordHash);
            Assert.DoesNotContain(BankApi.Pin, pin.Hash);
            Assert.False(await db.RefreshTokens.AnyAsync(t => t.TokenHash == Encoding.UTF8.GetBytes(client.RefreshToken)));
        });
    }
}
