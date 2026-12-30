using System.Security.Claims;
using BankApp.Api.Infrastructure.Identity;

namespace BankApp.Api.Application;

/// <summary>The person making the request, taken from their validated access token.</summary>
public record Actor(Guid UserId, Guid SessionId, bool IsOperator)
{
    public static Actor From(ClaimsPrincipal principal) => new(
        Guid.Parse(principal.FindFirstValue(TokenClaims.UserId)!),
        Guid.Parse(principal.FindFirstValue(TokenClaims.SessionId)!),
        principal.IsInRole(Roles.Operator));
}

public static class TokenClaims
{
    public const string UserId = "sub";
    public const string SessionId = "sid";
    public const string Role = "role";
}
