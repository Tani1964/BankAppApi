using BankApp.Api.Application;
using BankApp.Api.Contracts;
using BankApp.Api.Infrastructure.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BankApp.Api.Controllers;

[ApiController]
[Authorize(Roles = Roles.Operator)]
[Route("api/v1/operations/accounts")]
public class OperationsController(IAccountService accounts) : ControllerBase
{
    /// <summary>Operators only: finds customer accounts.</summary>
    [HttpGet]
    public Task<PagedResponse<AccountResponse>> Search([FromQuery] AccountSearchQuery query, CancellationToken ct) =>
        accounts.SearchAsync(query, ct);

    /// <summary>Operators only: stops all payments in and out of an account.</summary>
    [HttpPost("{accountId:guid}/freeze")]
    [ProducesResponseType<AccountResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public Task<AccountResponse> Freeze(Guid accountId, ReasonRequest request, CancellationToken ct) =>
        accounts.FreezeAsync(Actor.From(User), accountId, request.Reason, ct);

    /// <summary>Operators only: allows payments again.</summary>
    [HttpPost("{accountId:guid}/unfreeze")]
    [ProducesResponseType<AccountResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public Task<AccountResponse> Unfreeze(Guid accountId, ReasonRequest request, CancellationToken ct) =>
        accounts.UnfreezeAsync(Actor.From(User), accountId, request.Reason, ct);
}
