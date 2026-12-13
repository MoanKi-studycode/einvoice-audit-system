using EInvoiceAudit.Api.Filters;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Application.Common.Security;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Application.Features.Reconciliation;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Domain.Exceptions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace EInvoiceAudit.Api.Controllers;

[ApiController]
[Route("api/v1/reconciliation")]
[Authorize(Policy = AuthPolicies.RequireAnyRole)]
public sealed class ReconciliationController : ControllerBase
{
    private readonly IReconciliationService _reconciliationService;

    public ReconciliationController(IReconciliationService reconciliationService)
    {
        _reconciliationService = reconciliationService;
    }

    [HttpPost("run")]
    [Authorize(Policy = AuthPolicies.RequireAccountantOrAdmin)]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(UploadRequestLimits.MaxRequestBytes)]
    [UploadRequestSizeGuard]
    [ProducesResponseType(StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType(typeof(ReconciliationRunResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<ReconciliationRunResponse>> Run(
        IFormFile? file,
        [FromForm] string? direction,
        [FromForm] DateOnly? periodFrom,
        [FromForm] DateOnly? periodTo,
        CancellationToken cancellationToken)
    {
        var uploaded = file ?? (Request.HasFormContentType ? Request.Form.Files.FirstOrDefault() : null);
        if (uploaded is null)
        {
            throw new DomainException("NO_FILES_PROVIDED", "A GDT .xlsx or .zip file must be uploaded.", 400);
        }

        if (!Enum.TryParse<InvoiceDirection>(direction?.Trim(), ignoreCase: true, out var parsedDirection))
        {
            throw new DomainException("INVALID_DIRECTION", "Direction must be either 'INPUT' or 'OUTPUT'.", 400);
        }

        if (!periodFrom.HasValue || !periodTo.HasValue)
        {
            throw new DomainException("INVALID_PERIOD", "Both periodFrom and periodTo (YYYY-MM-DD) are required.", 400);
        }

        await using var ms = new MemoryStream();
        await uploaded.CopyToAsync(ms, cancellationToken);

        var response = await _reconciliationService.RunAsync(
            new ReconciliationRunRequest(
                Direction: parsedDirection,
                PeriodFrom: periodFrom.Value,
                PeriodTo: periodTo.Value,
                FileName: uploaded.FileName,
                FileContent: ms.ToArray()),
            cancellationToken);

        return Ok(response);
    }

    [HttpGet("sessions")]
    [ProducesResponseType(typeof(IReadOnlyList<ReconciliationSessionListItemDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<ReconciliationSessionListItemDto>>> ListSessions(CancellationToken cancellationToken)
    {
        var sessions = await _reconciliationService.ListSessionsAsync(cancellationToken);
        return Ok(sessions);
    }

    [HttpGet("sessions/{id:guid}")]
    [ProducesResponseType(typeof(ReconciliationRunResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ReconciliationRunResponse>> GetSession(Guid id, CancellationToken cancellationToken)
    {
        var session = await _reconciliationService.GetSessionAsync(id, cancellationToken);
        return Ok(session);
    }
}
