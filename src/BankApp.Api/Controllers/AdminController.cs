using System.ComponentModel.DataAnnotations;
using BankApp.Api.Application;
using BankApp.Api.Contracts;
using BankApp.Api.Infrastructure.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BankApp.Api.Controllers;

[ApiController]
[Authorize(Roles = Roles.Admin)]
[Route("api/v1/admin")]
public class AdminController(IAdminService admin, IReconciliationService reconciliation) : ControllerBase
{
    private const string RolePattern = $"^({Roles.Operator}|{Roles.Admin})$";

    /// <summary>Admins only: finds a user by their exact email address.</summary>
    [HttpGet("users")]
    [ProducesResponseType<UserResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public Task<UserResponse> FindUser([FromQuery, Required, StringLength(254)] string email, CancellationToken ct) =>
        admin.FindUserAsync(email, ct);

    /// <summary>Admins only: gives a user the Operator or Admin role and ends their sessions.</summary>
    [HttpPut("users/{userId:guid}/roles/{role}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> GrantRole(Guid userId, [RegularExpression(RolePattern)] string role, CancellationToken ct)
    {
        await admin.SetRoleAsync(Actor.From(User).UserId, userId, role, granted: true, ct);
        return NoContent();
    }

    /// <summary>Admins only: takes a role away and ends the user's sessions.</summary>
    [HttpDelete("users/{userId:guid}/roles/{role}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> RemoveRole(Guid userId, [RegularExpression(RolePattern)] string role, CancellationToken ct)
    {
        await admin.SetRoleAsync(Actor.From(User).UserId, userId, role, granted: false, ct);
        return NoContent();
    }

    /// <summary>Admins only: checks every balance against the ledger.</summary>
    [HttpGet("reconciliation")]
    public Task<ReconciliationReport> Reconcile(CancellationToken ct) => reconciliation.RunAsync(ct);

    /// <summary>Admins only: who did what, newest first.</summary>
    [HttpGet("audit-events")]
    public Task<PagedResponse<AuditEventResponse>> AuditEvents(
        [FromQuery, StringLength(100)] string? subjectId, [FromQuery] PageQuery page, CancellationToken ct) =>
        admin.GetAuditEventsAsync(subjectId, page, ct);
}
