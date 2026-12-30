using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using BankApp.Api.Contracts;
using BankApp.Api.Infrastructure.Identity;
using BankApp.IntegrationTests.Support;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace BankApp.IntegrationTests;

public class AuthorizationTests(BankApi api) : IClassFixture<BankApi>
{
    private IEnumerable<(string Method, string Url, RouteEndpoint Endpoint)> Endpoints() =>
        from endpoint in api.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
        where endpoint.Metadata.GetMetadata<ControllerActionDescriptor>() != null
        let method = endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods.Single()
        let url = "/" + Regex.Replace(endpoint.RoutePattern.RawText!, @"\{(\w+)[^}]*\}",
            m => m.Groups[1].Value switch { "reference" => "TXN-1", "role" => "Admin", _ => Guid.NewGuid().ToString() })
        select (method, url, endpoint);

    private static HttpRequestMessage Request(string method, string url) =>
        new(new HttpMethod(method), url) { Content = method == "GET" ? null : JsonContent.Create(new { }) };

    // These two look endpoints up rather than listing them, so a new one can't be forgotten.
    [Fact]
    public async Task OnlyLoginEndpoints_WorkWithoutALogin()
    {
        var open = Endpoints().Where(e => e.Endpoint.Metadata.GetMetadata<IAllowAnonymous>() != null).Select(e => e.Url);
        Assert.Equal(["/api/v1/auth/login", "/api/v1/auth/refresh", "/api/v1/auth/register"], open.Order());

        var http = api.CreateClient();
        foreach (var (method, url, _) in Endpoints().Where(e => e.Endpoint.Metadata.GetMetadata<IAllowAnonymous>() == null))
        {
            await (await http.SendAsync(Request(method, url))).AssertProblemAsync(HttpStatusCode.Unauthorized);
        }
    }

    [Fact]
    public async Task StaffEndpoints_AreForbiddenToCustomersAndTheOtherStaffRole()
    {
        var customer = await api.NewUserAsync(withPin: false);
        var staff = new Dictionary<string, BankClient>
        {
            [Roles.Operator] = await api.OperatorAsync(),
            [Roles.Admin] = await api.NewUserAsync(Roles.Admin, withPin: false)
        };
        var restricted = Endpoints().Where(e => e.Url.Contains("/operations/") || e.Url.Contains("/admin/")).ToList();
        Assert.Equal(10, restricted.Count);

        foreach (var (method, url, _) in restricted)
        {
            var other = staff[url.Contains("/admin/") ? Roles.Operator : Roles.Admin];
            await (await customer.Http.SendAsync(Request(method, url))).AssertProblemAsync(HttpStatusCode.Forbidden);
            await (await other.Http.SendAsync(Request(method, url))).AssertProblemAsync(HttpStatusCode.Forbidden);
        }
    }

    [Fact]
    public async Task SomeoneElsesAccount_LooksLikeItDoesNotExist()
    {
        var (_, account) = await api.NewCustomerAsync(100);
        var receipt = await api.FundAsync(account, 1);
        var (thief, thiefAccount) = await api.NewCustomerAsync();

        await (await thief.Http.GetAsync($"/api/v1/accounts/{account.Id}")).AssertProblemAsync(HttpStatusCode.NotFound);
        await (await thief.Http.GetAsync($"/api/v1/accounts/{account.Id}/transactions")).AssertProblemAsync(HttpStatusCode.NotFound);
        await (await thief.Http.PostAsync($"/api/v1/accounts/{account.Id}/close", null)).AssertProblemAsync(HttpStatusCode.NotFound);
        await (await thief.Http.GetAsync($"/api/v1/transactions/{receipt.Reference}")).AssertProblemAsync(HttpStatusCode.NotFound);
        await (await thief.TransferAsync(account, thiefAccount.Number, 10)).AssertProblemAsync(HttpStatusCode.NotFound, "accountNotFound");
        await (await thief.WithdrawAsync(account, 10)).AssertProblemAsync(HttpStatusCode.NotFound, "accountNotFound");
        Assert.DoesNotContain(account.Number, await thief.Http.GetStringAsync("/api/v1/accounts"));
        Assert.Equal(101, await api.BalanceAsync(account));
    }

    [Theory]
    [InlineData("balance", "1000000")]
    [InlineData("ownerId", "\"00000000-0000-0000-0000-000000000001\"")]
    [InlineData("status", "\"active\"")]
    public async Task ExtraFields_AreRefused(string field, string value)
    {
        var client = await api.NewUserAsync(withPin: false);
        var body = $$"""{ "name": "Mine", "type": "savings", "currency": "NGN", "{{field}}": {{value}} }""";
        var response = await client.Http.PostAsync("/api/v1/accounts", new StringContent(body, System.Text.Encoding.UTF8, "application/json"));
        await response.AssertProblemAsync(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Staff_CannotOperateOnTheirOwnAccounts()
    {
        var staff = await api.NewUserAsync(Roles.Operator);
        var own = await staff.OpenAccountAsync();
        await api.FundAsync(own, 100);
        var spent = await (await staff.WithdrawAsync(own, 40)).ReadAsync<ReceiptResponse>(HttpStatusCode.Created);

        await (await staff.DepositAsync(own.Number, 1000)).AssertProblemAsync(HttpStatusCode.Forbidden, "conflictOfInterest");
        await (await staff.ReverseAsync(spent.Reference)).AssertProblemAsync(HttpStatusCode.Forbidden, "conflictOfInterest");
        await (await staff.SetFrozenAsync(own, true)).AssertProblemAsync(HttpStatusCode.Forbidden, "conflictOfInterest");
        Assert.Equal(60, await api.BalanceAsync(own));
    }

    [Fact]
    public async Task Roles_TakeEffectAtOnce_AreAudited_AndCannotBeSelfAssigned()
    {
        var admin = await api.NewUserAsync(Roles.Admin, withPin: false);
        var person = await api.NewUserAsync(withPin: false);
        string Role(Guid user, string role) => $"/api/v1/admin/users/{user}/roles/{role}";

        await (await admin.Http.PutAsync(Role(admin.UserId, Roles.Operator), null)).AssertProblemAsync(HttpStatusCode.Forbidden, "conflictOfInterest");
        await (await admin.Http.PutAsync(Role(person.UserId, "Owner"), null)).AssertProblemAsync(HttpStatusCode.BadRequest);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.Http.PutAsync(Role(person.UserId, Roles.Operator), null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await person.Http.GetAsync("/api/v1/me")).StatusCode);
        await person.LoginAsync();
        Assert.Equal(HttpStatusCode.OK, (await person.Http.GetAsync("/api/v1/operations/accounts")).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.Http.DeleteAsync(Role(person.UserId, Roles.Operator))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await person.Http.GetAsync("/api/v1/operations/accounts")).StatusCode);

        var events = await admin.Http.GetFromJsonAsync<PagedResponse<AuditEventResponse>>(
            $"/api/v1/admin/audit-events?subjectId={person.UserId}", BankApi.Json);
        Assert.Equal(["RoleRemoved", "RoleGranted"], events!.Items.Select(e => e.Action));
        Assert.All(events.Items, e => Assert.Equal(admin.UserId, e.ActorId));
    }
}
