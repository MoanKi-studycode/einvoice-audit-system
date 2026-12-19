using EInvoiceAudit.Application.Common.Security;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Application.Features.Admin;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace EInvoiceAudit.Api.Controllers;

[ApiController]
[Route("api/v1/admin")]
[Authorize(Policy = AuthPolicies.RequireAdmin)]
public sealed class AdminController : ControllerBase
{
    private readonly IAdminService _adminService;

    public AdminController(IAdminService adminService)
    {
        _adminService = adminService;
    }

    [HttpGet("company")]
    [ProducesResponseType(typeof(CompanyProfileDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<CompanyProfileDto>> GetCompany(CancellationToken cancellationToken)
    {
        var profile = await _adminService.GetCompanyAsync(cancellationToken);
        return Ok(profile);
    }

    [HttpPut("company")]
    [ProducesResponseType(typeof(CompanyProfileDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<CompanyProfileDto>> UpdateCompany(
        [FromBody] UpdateCompanyRequest request,
        CancellationToken cancellationToken)
    {
        var updated = await _adminService.UpdateCompanyAsync(request, cancellationToken);
        return Ok(updated);
    }

    [HttpGet("risk-thresholds")]
    [ProducesResponseType(typeof(RiskThresholdsDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<RiskThresholdsDto>> GetRiskThresholds(CancellationToken cancellationToken)
    {
        var thresholds = await _adminService.GetRiskThresholdsAsync(cancellationToken);
        return Ok(thresholds);
    }

    [HttpPut("risk-thresholds")]
    [ProducesResponseType(typeof(RiskThresholdsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<RiskThresholdsDto>> UpdateRiskThresholds(
        [FromBody] UpdateRiskThresholdsRequest request,
        CancellationToken cancellationToken)
    {
        var updated = await _adminService.UpdateRiskThresholdsAsync(request, cancellationToken);
        return Ok(updated);
    }

    [HttpGet("users")]
    [ProducesResponseType(typeof(IReadOnlyList<UserDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<UserDto>>> ListUsers(CancellationToken cancellationToken)
    {
        var users = await _adminService.ListUsersAsync(cancellationToken);
        return Ok(users);
    }

    [HttpPost("users")]
    [ProducesResponseType(typeof(UserDto), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<UserDto>> CreateUser(
        [FromBody] CreateUserRequest request,
        CancellationToken cancellationToken)
    {
        var created = await _adminService.CreateUserAsync(request, cancellationToken);
        return Created($"/api/v1/admin/users/{created.Id}", created);
    }

    [HttpPatch("users/{id:guid}")]
    [ProducesResponseType(typeof(UserDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<UserDto>> UpdateUser(
        Guid id,
        [FromBody] UpdateUserRequest request,
        CancellationToken cancellationToken)
    {
        var updated = await _adminService.UpdateUserAsync(id, request, cancellationToken);
        return Ok(updated);
    }

    [HttpDelete("users/{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> DeleteUser(
        Guid id,
        [FromBody] DeleteUserRequest request,
        CancellationToken cancellationToken)
    {
        await _adminService.DeleteUserAsync(id, request, cancellationToken);
        return NoContent();
    }

    [HttpGet("audit-logs")]
    [ProducesResponseType(typeof(AuditLogListResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<AuditLogListResponse>> ListAuditLogs(
        [FromQuery] string? action,
        [FromQuery] Guid? userId,
        [FromQuery] DateOnly? fromDate,
        [FromQuery] DateOnly? toDate,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50,
        CancellationToken cancellationToken = default)
    {
        var result = await _adminService.ListAuditLogsAsync(
            new AuditLogListQuery(action, userId, fromDate, toDate, page, pageSize),
            cancellationToken);
        return Ok(result);
    }
}
