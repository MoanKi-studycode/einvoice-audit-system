using EInvoiceAudit.Application.Common.Security;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Application.Features.Reports;
using EInvoiceAudit.Domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace EInvoiceAudit.Api.Controllers;

[ApiController]
[Route("api/v1/reports")]
[Authorize(Policy = AuthPolicies.RequireAnyRole)]
public sealed class ReportsController : ControllerBase
{
    private readonly IReportService _reportService;

    public ReportsController(IReportService reportService)
    {
        _reportService = reportService;
    }

    [HttpGet("summary")]
    [ProducesResponseType(typeof(ReportSummaryResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<ReportSummaryResponse>> GetSummary(
        [FromQuery] InvoiceDirection? direction,
        [FromQuery] DateOnly? fromDate,
        [FromQuery] DateOnly? toDate,
        CancellationToken cancellationToken)
    {
        var response = await _reportService.GetSummaryAsync(
            new ReportSummaryQuery(direction, fromDate, toDate),
            cancellationToken);
        return Ok(response);
    }

    [HttpGet("export-excel")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> ExportExcel(
        [FromQuery] InvoiceDirection? direction,
        [FromQuery] DateOnly? fromDate,
        [FromQuery] DateOnly? toDate,
        [FromQuery] bool onlyVerified = true,
        CancellationToken cancellationToken = default)
    {
        var result = await _reportService.ExportExcelAsync(
            new ReportExportQuery(direction, fromDate, toDate, onlyVerified),
            cancellationToken);
        return File(result.Content, result.ContentType, result.FileName);
    }
}
