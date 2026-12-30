using System.ComponentModel.DataAnnotations;
using BankApp.Api.Application;
using BankApp.Api.Contracts;
using BankApp.Api.Http;
using BankApp.Api.Infrastructure.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace BankApp.Api.Controllers;

/// <summary>Everything that moves money. All of it is simulated: no real payment system is involved.</summary>
[ApiController]
[Route("api/v1")]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
public class PaymentsController(IPaymentService payments) : ControllerBase
{
    public const string ReplayedHeader = "Idempotency-Replayed";
    private const string KeyHeader = "Idempotency-Key";
    private const string KeyPattern = "^[A-Za-z0-9_-]{8,100}$";

    /// <summary>Sends money from your account to any account in the same currency.</summary>
    [HttpPost("transfers")]
    [EnableRateLimiting(RateLimits.Payments)]
    [ProducesResponseType<ReceiptResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Transfer(
        [FromHeader(Name = KeyHeader), Required, RegularExpression(KeyPattern)] string idempotencyKey,
        TransferRequest request, CancellationToken ct) =>
        Receipt(await payments.TransferAsync(Actor.From(User), idempotencyKey, request, ct));

    /// <summary>Simulates taking cash out of your account.</summary>
    [HttpPost("withdrawals")]
    [EnableRateLimiting(RateLimits.Payments)]
    [ProducesResponseType<ReceiptResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Withdraw(
        [FromHeader(Name = KeyHeader), Required, RegularExpression(KeyPattern)] string idempotencyKey,
        WithdrawalRequest request, CancellationToken ct) =>
        Receipt(await payments.WithdrawAsync(Actor.From(User), idempotencyKey, request, ct));

    /// <summary>Operators only: simulates money arriving in a customer's account.</summary>
    [HttpPost("operations/deposits")]
    [Authorize(Roles = Roles.Operator)]
    [EnableRateLimiting(RateLimits.Payments)]
    [ProducesResponseType<ReceiptResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Deposit(
        [FromHeader(Name = KeyHeader), Required, RegularExpression(KeyPattern)] string idempotencyKey,
        DepositRequest request, CancellationToken ct) =>
        Receipt(await payments.DepositAsync(Actor.From(User), idempotencyKey, request, ct));

    /// <summary>Operators only: undoes a transaction by posting an opposite one.</summary>
    [HttpPost("operations/transactions/{reference}/reversal")]
    [Authorize(Roles = Roles.Operator)]
    [EnableRateLimiting(RateLimits.Payments)]
    [ProducesResponseType<ReceiptResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Reverse(
        [FromHeader(Name = KeyHeader), Required, RegularExpression(KeyPattern)] string idempotencyKey,
        [StringLength(40)] string reference, ReasonRequest request, CancellationToken ct) =>
        Receipt(await payments.ReverseAsync(Actor.From(User), idempotencyKey, reference, request.Reason, ct));

    /// <summary>The receipt for a transaction you took part in.</summary>
    [HttpGet("transactions/{reference}")]
    [ProducesResponseType<ReceiptResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public Task<ReceiptResponse> GetReceipt([StringLength(40)] string reference, CancellationToken ct) =>
        payments.GetReceiptAsync(Actor.From(User), reference, ct);

    private CreatedAtActionResult Receipt(PaymentResult result)
    {
        // Same answer as the first time, plus a header saying that nothing new happened.
        if (result.IsReplay) Response.Headers[ReplayedHeader] = "true";
        return CreatedAtAction(nameof(GetReceipt), new { reference = result.Receipt.Reference }, result.Receipt);
    }
}
