using System.Text.Json;
using BankApp.Api.Infrastructure;
using BankApp.Domain;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace BankApp.Api.Http;

/// <summary>Turns every exception into ProblemDetails. Unexpected ones are logged and reveal nothing.</summary>
public class ApiExceptionHandler(IProblemDetailsService problems, ILogger<ApiExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken ct)
    {
        if (exception is OperationCanceledException && context.RequestAborted.IsCancellationRequested)
        {
            context.Response.StatusCode = StatusCodes.Status499ClientClosedRequest;
            return true;
        }

        var (status, code, detail) = exception switch
        {
            BusinessRuleException rule => (StatusFor(rule.Code), rule.Code.ToString(), rule.Message),
            DbUpdateConcurrencyException => (StatusCodes.Status409Conflict, "ConcurrentChange",
                "This was changed by someone else at the same time. Please try again."),
            BadHttpRequestException bad => (bad.StatusCode, "BadRequest", "The request could not be read."),
            _ when exception.IsUnsupportedText() => (StatusCodes.Status400BadRequest, "UnsupportedText",
                "The request contains a character that can't be used."),
            _ => (StatusCodes.Status500InternalServerError, "Unexpected", "Something went wrong on our side.")
        };

        if (status == StatusCodes.Status500InternalServerError)
        {
            logger.LogError(exception, "Unhandled exception");
        }

        context.Response.StatusCode = status;
        return await problems.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = context,
            ProblemDetails = new ProblemDetails
            {
                Status = status,
                Detail = detail,
                Extensions = { ["code"] = JsonNamingPolicy.CamelCase.ConvertName(code) }
            }
        });
    }

    public static int StatusFor(ErrorCode code) => code switch
    {
        ErrorCode.InvalidAmount or ErrorCode.PinTooWeak or ErrorCode.PasswordRejected => StatusCodes.Status400BadRequest,
        ErrorCode.CredentialsInvalid or ErrorCode.SessionInvalid => StatusCodes.Status401Unauthorized,
        ErrorCode.PinInvalid or ErrorCode.ConflictOfInterest => StatusCodes.Status403Forbidden,
        ErrorCode.AccountNotFound or ErrorCode.TransactionNotFound or ErrorCode.UserNotFound => StatusCodes.Status404NotFound,
        ErrorCode.AlreadyReversed or ErrorCode.InvalidStatusChange or ErrorCode.EmailTaken or ErrorCode.PinAlreadySet
            or ErrorCode.AccountNotEmpty or ErrorCode.AccountLimitReached => StatusCodes.Status409Conflict,
        ErrorCode.PinLocked => StatusCodes.Status423Locked,
        _ => StatusCodes.Status422UnprocessableEntity
    };
}
