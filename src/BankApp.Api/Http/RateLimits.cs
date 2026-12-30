using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Threading.RateLimiting;
using BankApp.Api.Application;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace BankApp.Api.Http;

/// <summary>Counts are kept in memory, so several servers would each allow the full amount.</summary>
public static class RateLimits
{
    public const string Auth = "auth";
    public const string Payments = "payments";

    public static void Configure(RateLimiterOptions options)
    {
        options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
        options.OnRejected = async (context, _) =>
        {
            if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
            {
                context.HttpContext.Response.Headers.RetryAfter =
                    Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
            }

            await context.HttpContext.RequestServices.GetRequiredService<IProblemDetailsService>().TryWriteAsync(new()
            {
                HttpContext = context.HttpContext,
                ProblemDetails = new ProblemDetails
                {
                    Status = StatusCodes.Status429TooManyRequests,
                    Detail = "Too many requests. Please wait and try again.",
                    Extensions = { ["code"] = "rateLimited" }
                }
            });
        };

        options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
            PerMinute($"all:{UserOrAddress(context)}", Limits(context).GeneralPerMinute));

        // By address, because people logging in aren't identified yet.
        options.AddPolicy(Auth, context => PerMinute(Address(context), Limits(context).AuthPerMinute));
        options.AddPolicy(Payments, context => PerMinute(UserOrAddress(context), Limits(context).PaymentsPerMinute));
    }

    private static Application.RateLimitOptions Limits(HttpContext context) =>
        context.RequestServices.GetRequiredService<IOptions<Application.RateLimitOptions>>().Value;

    private static RateLimitPartition<string> PerMinute(string key, int permits) =>
        RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = permits,
            Window = TimeSpan.FromMinutes(1)
        });

    private static string UserOrAddress(HttpContext context) =>
        context.User.FindFirst(TokenClaims.UserId)?.Value ?? Address(context);

    private static string Address(HttpContext context)
    {
        var address = context.Connection.RemoteIpAddress ?? IPAddress.None;
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();

        // One IPv6 connection controls a whole /64 network, so count that as one address.
        return address.AddressFamily == AddressFamily.InterNetworkV6
            ? Convert.ToHexString(address.GetAddressBytes(), 0, 8)
            : address.ToString();
    }
}
