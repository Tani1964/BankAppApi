using System.Diagnostics;
using System.Text.RegularExpressions;

namespace BankApp.Api.Http;

/// <summary>
/// Gives each request an id that appears in its response, its errors and every log line, and
/// writes one log line per request. Bodies, headers and query strings are never logged.
/// </summary>
public partial class CorrelationIdMiddleware(RequestDelegate next, ILogger<CorrelationIdMiddleware> logger)
{
    public const string Header = "X-Correlation-ID";

    public async Task InvokeAsync(HttpContext context)
    {
        // Only accept a plain id from the client, so nobody can write their own text into the logs.
        var supplied = context.Request.Headers[Header].ToString();
        var id = ValidId().IsMatch(supplied) ? supplied : Guid.NewGuid().ToString("N");
        context.TraceIdentifier = id;
        context.Response.Headers[Header] = id;
        context.Response.OnStarting(() =>
        {
            context.Response.Headers[Header] = id; // The exception handler clears headers.
            return Task.CompletedTask;
        });

        var started = Stopwatch.GetTimestamp();
        using (logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = id }))
        {
            try
            {
                await next(context);
            }
            finally
            {
                var route = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? "(no route)";
                var level = route.StartsWith("/health") ? LogLevel.Debug : LogLevel.Information; // Probes run every few seconds.
                logger.Log(level, "{Method} {Route} responded {Status} in {Elapsed:0.0} ms",
                    context.Request.Method, route, context.Response.StatusCode, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            }
        }
    }

    [GeneratedRegex(@"\A[A-Za-z0-9_-]{8,64}\z")]
    private static partial Regex ValidId();
}
