using EInvoiceAudit.Application.Common.Security;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Application.Features.Reports;
using EInvoiceAudit.Application.Features.TaxRisk;
using EInvoiceAudit.Application.Features.VatEstimate;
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
    private readonly ITaxRiskRadarService _taxRiskRadarService;
    private readonly IVatEstimateService _vatEstimateService;
    private readonly IReportExportService _reportExportService;

    public ReportsController(
        IReportService reportService,
        ITaxRiskRadarService taxRiskRadarService,
        IVatEstimateService vatEstimateService,
        IReportExportService reportExportService)
    {
        _reportService = reportService;
        _taxRiskRadarService = taxRiskRadarService;
        _vatEstimateService = vatEstimateService;
        _reportExportService = reportExportService;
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

    [HttpGet("tax-risk-radar")]
    [ProducesResponseType(typeof(TaxRiskRadarResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<TaxRiskRadarResponse>> GetTaxRiskRadar(
        [FromQuery] InvoiceDirection? direction,
        [FromQuery] DateOnly? fromDate,
        [FromQuery] DateOnly? toDate,
        [FromQuery] RiskSeverity? severity,
        [FromQuery] RiskRule? ruleCode,
        [FromQuery] bool includeInputNumberGaps = false,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        var response = await _taxRiskRadarService.GetRadarAsync(
            new TaxRiskRadarQuery(direction, fromDate, toDate, severity, ruleCode, includeInputNumberGaps, page, pageSize),
            cancellationToken);
        return Ok(response);
    }

    [HttpGet("vat-estimate")]
    [ProducesResponseType(typeof(VatEstimateResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<VatEstimateResponse>> GetVatEstimate(
        [FromQuery] int? year,
        [FromQuery] VatPeriodType? periodType,
        [FromQuery] int? period,
        [FromQuery] decimal? vatCarriedForwardVnd,
        [FromQuery] VatEstimateGroup? group,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        var response = await _vatEstimateService.GetEstimateAsync(
            new VatEstimateQuery(year, periodType, period, vatCarriedForwardVnd, group, page, pageSize),
            cancellationToken);
        return Ok(response);
    }

    [HttpGet("export-excel")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> ExportExcel(
        [FromQuery] InvoiceDirection? direction,
        [FromQuery] DateOnly? fromDate,
        [FromQuery] DateOnly? toDate,
        [FromQuery] bool onlyVerified = true,
        [FromQuery] string? format = null,
        CancellationToken cancellationToken = default)
    {
        var result = await _reportExportService.ExportExcelAsync(
            new ReportExportQuery(direction, fromDate, toDate, onlyVerified, format),
            cancellationToken);
        return File(result.Content, result.ContentType, result.FileName);
    }
}
