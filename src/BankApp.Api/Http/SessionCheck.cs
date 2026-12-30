using BankApp.Api.Application;
using BankApp.Api.Infrastructure;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;

namespace BankApp.Api.Http;

/// <summary>
/// A signed token stays valid until it expires, which is too long after a logout or a stolen
/// phone. Checking its session costs one indexed read per request and makes logout immediate.
/// </summary>
public static class SessionCheck
{
    public static async Task EnsureActiveAsync(TokenValidatedContext context)
    {
        var provider = context.HttpContext.RequestServices;
        var now = provider.GetRequiredService<TimeProvider>().GetUtcNow();

        if (!Guid.TryParse(context.Principal?.FindFirst(TokenClaims.SessionId)?.Value, out var sessionId)
            || !Guid.TryParse(context.Principal.FindFirst(TokenClaims.UserId)?.Value, out var userId)
            || !await provider.GetRequiredService<BankDbContext>().Sessions.AnyAsync(
                s => s.Id == sessionId && s.UserId == userId && s.RevokedAt == null && s.ExpiresAt > now,
                context.HttpContext.RequestAborted))
        {
            context.Fail("The session has ended.");
        }
    }
}
