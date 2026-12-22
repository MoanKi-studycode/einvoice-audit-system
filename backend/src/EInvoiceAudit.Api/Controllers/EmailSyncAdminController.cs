using EInvoiceAudit.Application.Common.Security;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Application.Features.EmailSync;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace EInvoiceAudit.Api.Controllers;

[ApiController]
[Route("api/v1/admin/email-sync")]
[Authorize(Policy = AuthPolicies.RequireAdmin)]
public sealed class EmailSyncAdminController : ControllerBase
{
    private readonly IEmailSyncConfigService _service;

    public EmailSyncAdminController(IEmailSyncConfigService service)
    {
        _service = service;
    }

    [HttpGet]
    [ProducesResponseType(typeof(EmailSyncConfigDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<EmailSyncConfigDto>> Get(CancellationToken cancellationToken) =>
        Ok(await _service.GetAsync(cancellationToken));

    [HttpPut]
    [ProducesResponseType(typeof(EmailSyncConfigDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<EmailSyncConfigDto>> Update(
        [FromBody] UpdateEmailSyncConfigRequest request,
        CancellationToken cancellationToken) =>
        Ok(await _service.UpdateAsync(request, cancellationToken));

    [HttpDelete]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Delete(CancellationToken cancellationToken)
    {
        await _service.DeleteAsync(cancellationToken);
        return NoContent();
    }

    [HttpPost("test-connection")]
    [ProducesResponseType(typeof(EmailSyncConnectionTestResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<EmailSyncConnectionTestResultDto>> TestConnection(
        [FromBody] TestEmailSyncConnectionRequest request,
        CancellationToken cancellationToken) =>
        Ok(await _service.TestConnectionAsync(request, cancellationToken));
}
