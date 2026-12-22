using EInvoiceAudit.Application.Common.Security;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Application.Features.EmailSync;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace EInvoiceAudit.Api.Controllers;

[ApiController]
[Route("api/v1/email-sync")]
[Authorize(Policy = AuthPolicies.RequireAccountantOrAdmin)]
public sealed class EmailSyncController : ControllerBase
{
    private readonly IEmailSyncService _service;

    public EmailSyncController(IEmailSyncService service)
    {
        _service = service;
    }

    [HttpGet("status")]
    [ProducesResponseType(typeof(EmailSyncStatusDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<EmailSyncStatusDto>> Status(CancellationToken cancellationToken) =>
        Ok(await _service.GetStatusAsync(cancellationToken));

    [HttpPost("run")]
    [ProducesResponseType(typeof(EmailSyncRunStartedDto), StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<EmailSyncRunStartedDto>> Run(CancellationToken cancellationToken) =>
        Accepted(await _service.StartManualRunAsync(cancellationToken));

    [HttpGet("logs")]
    [ProducesResponseType(typeof(EmailSyncLogListResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<EmailSyncLogListResponse>> Logs(
        [FromQuery] EmailSyncLogListQuery query,
        CancellationToken cancellationToken) =>
        Ok(await _service.ListLogsAsync(query, cancellationToken));

    [HttpGet("logs/{id:guid}")]
    [ProducesResponseType(typeof(EmailSyncLogDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<EmailSyncLogDetailDto>> Log(Guid id, CancellationToken cancellationToken) =>
        Ok(await _service.GetLogAsync(id, cancellationToken));
}
