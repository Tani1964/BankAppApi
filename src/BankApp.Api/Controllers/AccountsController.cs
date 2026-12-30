using BankApp.Api.Application;
using BankApp.Api.Contracts;
using Microsoft.AspNetCore.Mvc;

namespace BankApp.Api.Controllers;

[ApiController]
[Route("api/v1/accounts")]
public class AccountsController(IAccountService accounts) : ControllerBase
{
    /// <summary>Opens a savings or current account with a zero balance.</summary>
    [HttpPost]
    [ProducesResponseType<AccountResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Open(OpenAccountRequest request, CancellationToken ct)
    {
        var account = await accounts.OpenAsync(Actor.From(User), request, ct);
        return CreatedAtAction(nameof(Get), new { accountId = account.Id }, account);
    }

    /// <summary>Your accounts.</summary>
    [HttpGet]
    public Task<IReadOnlyList<AccountResponse>> List(CancellationToken ct) => accounts.ListOwnAsync(Actor.From(User), ct);

    /// <summary>One account and its balance. Someone else's account returns 404.</summary>
    [HttpGet("{accountId:guid}")]
    [ProducesResponseType<AccountResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public Task<AccountResponse> Get(Guid accountId, CancellationToken ct) =>
        accounts.GetAsync(Actor.From(User), accountId, ct);

    /// <summary>The account's transactions, with filtering, searching, sorting and pages.</summary>
    [HttpGet("{accountId:guid}/transactions")]
    [ProducesResponseType<PagedResponse<HistoryItem>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public Task<PagedResponse<HistoryItem>> History(Guid accountId, [FromQuery] HistoryQuery query, CancellationToken ct) =>
        accounts.GetHistoryAsync(Actor.From(User), accountId, query, ct);

    /// <summary>Closes an empty account for good. Its history is kept.</summary>
    [HttpPost("{accountId:guid}/close")]
    [ProducesResponseType<AccountResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public Task<AccountResponse> Close(Guid accountId, CancellationToken ct) =>
        accounts.CloseAsync(Actor.From(User), accountId, ct);
}
