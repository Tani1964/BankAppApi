using BankApp.Api.Application;
using BankApp.Api.Contracts;
using BankApp.Api.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace BankApp.Api.Controllers;

[ApiController]
[Route("api/v1/me")]
public class MeController(IAuthService auth, IPinService pins) : ControllerBase
{
    /// <summary>Your profile.</summary>
    [HttpGet]
    public Task<UserResponse> Get(CancellationToken ct) => auth.GetUserAsync(Actor.From(User).UserId, ct);

    /// <summary>Sets your transaction PIN for the first time. Needs your password.</summary>
    [HttpPost("pin")]
    [EnableRateLimiting(RateLimits.Auth)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> CreatePin(CreatePinRequest request, CancellationToken ct)
    {
        await pins.CreateAsync(Actor.From(User).UserId, request, ct);
        return NoContent();
    }

    /// <summary>Changes your PIN. Needs the current one.</summary>
    [HttpPut("pin")]
    [EnableRateLimiting(RateLimits.Auth)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> ChangePin(ChangePinRequest request, CancellationToken ct)
    {
        await pins.ChangeAsync(Actor.From(User).UserId, request, ct);
        return NoContent();
    }

    /// <summary>Replaces a forgotten or locked PIN. Needs your password.</summary>
    [HttpPost("pin/reset")]
    [EnableRateLimiting(RateLimits.Auth)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> ResetPin(ResetPinRequest request, CancellationToken ct)
    {
        await pins.ResetAsync(Actor.From(User).UserId, request, ct);
        return NoContent();
    }
}
