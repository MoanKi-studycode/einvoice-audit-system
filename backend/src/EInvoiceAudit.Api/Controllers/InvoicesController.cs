using EInvoiceAudit.Api.Filters;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Application.Common.Security;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Application.Features.Evidence;
using EInvoiceAudit.Application.Features.Invoices;
using EInvoiceAudit.Application.Features.PaymentConfirmations;
using EInvoiceAudit.Application.Features.Upload;
using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Domain.Exceptions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace EInvoiceAudit.Api.Controllers;

[ApiController]
[Route("api/v1/invoices")]
[Authorize(Policy = AuthPolicies.RequireAnyRole)]
public sealed class InvoicesController : ControllerBase
{
    private readonly IInvoiceUploadService _uploadService;
    private readonly IInvoiceService _invoiceService;
    private readonly IEvidencePackService _evidencePackService;
    private readonly IPaymentConfirmationService _paymentConfirmationService;

    public InvoicesController(
        IInvoiceUploadService uploadService,
        IInvoiceService invoiceService,
        IEvidencePackService evidencePackService,
        IPaymentConfirmationService paymentConfirmationService)
    {
        _uploadService = uploadService;
        _invoiceService = invoiceService;
        _evidencePackService = evidencePackService;
        _paymentConfirmationService = paymentConfirmationService;
    }

    [HttpPut("payment-confirmations")]
    [Authorize(Policy = AuthPolicies.RequireAccountantOrAdmin)]
    [ProducesResponseType(typeof(UpdatePaymentConfirmationsResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<UpdatePaymentConfirmationsResponse>> UpdatePaymentConfirmations(
        [FromBody] UpdatePaymentConfirmationsRequest request,
        CancellationToken cancellationToken)
    {
        var response = await _paymentConfirmationService.UpdateAsync(request, cancellationToken);
        return Ok(response);
    }

    [HttpGet("upload-limits")]
    [Authorize(Policy = AuthPolicies.RequireAccountantOrAdmin)]
    [ProducesResponseType(typeof(UploadLimitsDto), StatusCodes.Status200OK)]
    public ActionResult<UploadLimitsDto> UploadLimits() => Ok(_uploadService.GetUploadLimits());

    [HttpPost("upload")]
    [Authorize(Policy = AuthPolicies.RequireAccountantOrAdmin)]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(UploadRequestLimits.MaxRequestBytes)]
    [UploadRequestSizeGuard]
    [ProducesResponseType(typeof(BatchUploadResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status413PayloadTooLarge)]
    public async Task<ActionResult<BatchUploadResponse>> Upload(
        [FromForm] string? direction,
        CancellationToken cancellationToken)
    {
        if (!Enum.TryParse<InvoiceDirection>(direction?.Trim(), ignoreCase: true, out var parsedDirection))
        {
            throw new DomainException("INVALID_DIRECTION", "Direction must be either 'INPUT' or 'OUTPUT'.", 400);
        }

        var formFiles = Request.HasFormContentType ? Request.Form.Files : null;
        if (formFiles is null || formFiles.Count == 0)
        {
            throw new DomainException("NO_FILES_PROVIDED", "At least one file (.xml, .pdf, or .zip) must be uploaded.", 400);
        }

        await _uploadService.EnsureBatchFileCountAsync(formFiles.Count, cancellationToken);

        var inputs = new List<UploadFileInput>(formFiles.Count);
        foreach (var formFile in formFiles)
        {
            await using var ms = new MemoryStream();
            await formFile.CopyToAsync(ms, cancellationToken);
            inputs.Add(new UploadFileInput(formFile.FileName, ms.ToArray()));
        }

        var response = await _uploadService.UploadBatchAsync(inputs, parsedDirection, cancellationToken);
        return Ok(response);
    }

    [HttpGet]
    [ProducesResponseType(typeof(InvoiceListResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<InvoiceListResponse>> List(
        [FromQuery] InvoiceDirection? direction,
        [FromQuery] AuditStatus? status,
        [FromQuery] DateOnly? fromDate,
        [FromQuery] DateOnly? toDate,
        [FromQuery] string? search,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] bool includeDeleted = false,
        CancellationToken cancellationToken = default)
    {
        var query = new InvoiceListQuery(direction, status, fromDate, toDate, search, page, pageSize, includeDeleted);
        var response = await _invoiceService.ListAsync(query, cancellationToken);
        return Ok(response);
    }

    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(InvoiceDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<InvoiceDetailDto>> GetById(Guid id, CancellationToken cancellationToken)
    {
        var response = await _invoiceService.GetByIdAsync(id, cancellationToken);
        return Ok(response);
    }

    [HttpGet("{id:guid}/audit-history")]
    [ProducesResponseType(typeof(InvoiceAuditHistoryDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<InvoiceAuditHistoryDto>> GetAuditHistory(Guid id, CancellationToken cancellationToken)
    {
        var response = await _invoiceService.GetAuditHistoryAsync(id, cancellationToken);
        return Ok(response);
    }

    [HttpPost("{id:guid}/attach-xml")]
    [Authorize(Policy = AuthPolicies.RequireAccountantOrAdmin)]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(UploadRequestLimits.MaxRequestBytes)]
    [UploadRequestSizeGuard]
    [ProducesResponseType(StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType(typeof(InvoiceDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<InvoiceDetailDto>> AttachXml(
        Guid id,
        IFormFile? file,
        CancellationToken cancellationToken)
    {
        var uploaded = file ?? (Request.HasFormContentType ? Request.Form.Files.FirstOrDefault() : null);
        if (uploaded is null)
        {
            throw new DomainException("NO_FILES_PROVIDED", "An XML file must be provided.", 400);
        }

        await using var ms = new MemoryStream();
        await uploaded.CopyToAsync(ms, cancellationToken);

        var response = await _invoiceService.AttachXmlAsync(
            id,
            new UploadFileInput(uploaded.FileName, ms.ToArray()),
            cancellationToken);
        return Ok(response);
    }

    [HttpPatch("{id:guid}/manual-key")]
    [Authorize(Policy = AuthPolicies.RequireAccountantOrAdmin)]
    [ProducesResponseType(typeof(InvoiceDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<InvoiceDetailDto>> UpdateManualKey(
        Guid id,
        [FromBody] ManualKeyRequest request,
        CancellationToken cancellationToken)
    {
        var response = await _invoiceService.UpdateManualKeyAsync(id, request, cancellationToken);
        return Ok(response);
    }

    [HttpPost("{id:guid}/retry-checks")]
    [Authorize(Policy = AuthPolicies.RequireAccountantOrAdmin)]
    [ProducesResponseType(typeof(InvoiceDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<InvoiceDetailDto>> RetryChecks(Guid id, CancellationToken cancellationToken)
    {
        var response = await _invoiceService.RetryChecksAsync(id, cancellationToken);
        return Ok(response);
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Policy = AuthPolicies.RequireAccountantOrAdmin)]
    [ProducesResponseType(typeof(SoftDeleteInvoiceResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<SoftDeleteInvoiceResponse>> SoftDelete(
        Guid id,
        [FromBody] SoftDeleteInvoiceRequest? request,
        CancellationToken cancellationToken)
    {
        if (request is null)
        {
            throw new DomainException("MISSING_DELETE_REASON", "A deletion reason is mandatory.", 400);
        }

        var response = await _invoiceService.SoftDeleteAsync(id, request, cancellationToken);
        return Ok(response);
    }

    [HttpPost("{id:guid}/restore")]
    [Authorize(Policy = AuthPolicies.RequireAdmin)]
    [ProducesResponseType(typeof(RestoreInvoiceResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<RestoreInvoiceResponse>> Restore(Guid id, CancellationToken cancellationToken)
    {
        var response = await _invoiceService.RestoreAsync(id, cancellationToken);
        return Ok(response);
    }

    [HttpGet("{id:guid}/files/{fileId:guid}/download")]
    [Authorize(Policy = AuthPolicies.RequireAccountantOrAdmin)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> DownloadFile(Guid id, Guid fileId, CancellationToken cancellationToken)
    {
        var result = await _invoiceService.DownloadFileAsync(id, fileId, cancellationToken);
        return File(result.Content, result.ContentType, result.FileName);
    }

    [HttpGet("{id:guid}/evidence-pack")]
    [Authorize(Policy = AuthPolicies.RequireAccountantOrAdmin)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ExportEvidencePack(Guid id, CancellationToken cancellationToken)
    {
        var result = await _evidencePackService.ExportAsync(id, cancellationToken);
        return File(result.Content, result.ContentType, result.FileName);
    }

    [HttpPost("export-zip")]
    [Authorize(Policy = AuthPolicies.RequireAccountantOrAdmin)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ExportZip(
        [FromBody] ExportZipRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _invoiceService.ExportZipAsync(request, cancellationToken);
        return File(result.Content, result.ContentType, result.FileName);
    }
}
