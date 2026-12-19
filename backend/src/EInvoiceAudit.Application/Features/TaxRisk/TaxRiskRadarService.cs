using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Application.Common.Validation;
using EInvoiceAudit.Application.DTOs;
using EInvoiceAudit.Application.Features.Reports;
using EInvoiceAudit.Domain.Exceptions;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace EInvoiceAudit.Application.Features.TaxRisk;

public sealed class TaxRiskRadarService : ITaxRiskRadarService
{
    private const string AmountMetricSuffix = "Vnd";

    private readonly IAppDbContext _dbContext;
    private readonly ICurrentUser _currentUser;
    private readonly ITaxRiskScanner _scanner;
    private readonly IDataMaskingService _dataMaskingService;
    private readonly IValidator<TaxRiskRadarQuery> _queryValidator;

    public TaxRiskRadarService(
        IAppDbContext dbContext,
        ICurrentUser currentUser,
        ITaxRiskScanner scanner,
        IDataMaskingService dataMaskingService,
        IValidator<TaxRiskRadarQuery> queryValidator)
    {
        _dbContext = dbContext;
        _currentUser = currentUser;
        _scanner = scanner;
        _dataMaskingService = dataMaskingService;
        _queryValidator = queryValidator;
    }

    public async Task<TaxRiskRadarResponse> GetRadarAsync(
        TaxRiskRadarQuery query,
        CancellationToken cancellationToken = default)
    {
        if (!_currentUser.IsAuthenticated || _currentUser.CompanyId is not { } companyId)
        {
            throw new UnauthorizedDomainException("Authenticated user context is required.");
        }

        await ValidationHelper.ValidateAndThrowDomainAsync(_queryValidator, query, cancellationToken);
        var (fromDate, toDate) = ReportPeriod.Resolve(query.FromDate, query.ToDate);
        var settings = await LoadSettingsAsync(companyId, cancellationToken);
        var shouldMask = _dataMaskingService.ShouldMask(_currentUser.Role, settings);

        var scan = await _scanner.ScanAsync(
            new TaxRiskScanRequest(companyId, settings, fromDate, toDate, query.Direction, query.IncludeInputNumberGaps),
            cancellationToken);
        var findings = scan.Findings
            .Where(finding => query.Severity is null || finding.Severity == query.Severity)
            .Where(finding => query.RuleCode is null || finding.Rule == query.RuleCode)
            .OrderBy(finding => finding.Severity)
            .ThenBy(finding => finding.Rule)
            .ThenByDescending(finding => finding.Invoices[0].IssueDate)
            .ThenBy(finding => finding.Key, StringComparer.Ordinal)
            .ToList();

        return new TaxRiskRadarResponse(
            FromDate: fromDate,
            ToDate: toDate,
            Kpis: TaxRiskKpis.Calculate(findings),
            Items: findings
                .Skip(Paging.Offset(query.Page, query.PageSize))
                .Take(query.PageSize)
                .Select(finding => MapFinding(finding, shouldMask))
                .ToList(),
            TotalCount: findings.Count,
            Page: query.Page,
            PageSize: query.PageSize,
            Unevaluated: scan.Unevaluated
                .Select(group => new UnevaluatedInvoicesDto(group.Reason.ToString(), group.InvoiceIds.Count))
                .ToList(),
            PriceSpikeThresholdPct: settings.PriceSpikeThresholdPct,
            Thresholds: RiskThresholdsDto.From(settings.Risk));
    }

    private async Task<CompanySettings> LoadSettingsAsync(Guid companyId, CancellationToken cancellationToken)
    {
        var company = await _dbContext.Companies
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == companyId, cancellationToken)
            ?? throw new NotFoundException("Company profile was not found.", "COMPANY_NOT_FOUND");
        return CompanySettings.Parse(company.SettingsJson);
    }

    private RiskFindingDto MapFinding(RiskFinding finding, bool shouldMask) =>
        new(
            Key: finding.Key,
            RuleCode: finding.Rule.ToString(),
            Severity: finding.Severity.ToString(),
            Message: _dataMaskingService.MaskText(finding.Message, shouldMask)!,
            Invoices: finding.Invoices.Select(invoice => MapInvoice(invoice, shouldMask)).ToList(),
            Metrics: finding.Metrics.ToDictionary(
                metric => metric.Key,
                metric => metric.Key.EndsWith(AmountMetricSuffix, StringComparison.Ordinal)
                    ? metric.Value
                    : _dataMaskingService.MaskText(metric.Value, shouldMask)!),
            NumberRanges: finding.NumberRanges,
            LegalBases: finding.LegalBases);

    private RiskInvoiceDto MapInvoice(RiskInvoice invoice, bool shouldMask) =>
        new(
            Id: invoice.Id,
            Direction: invoice.Direction.ToString(),
            TemplateCode: invoice.TemplateCode,
            SerialCode: invoice.SerialCode,
            InvoiceNumber: invoice.InvoiceNumber,
            IssueDate: invoice.IssueDate,
            SellerTaxCode: _dataMaskingService.MaskTaxCode(invoice.SellerTaxCode, shouldMask) ?? invoice.SellerTaxCode,
            SellerName: _dataMaskingService.MaskText(invoice.SellerName, shouldMask)!,
            TotalAmountVnd: invoice.TotalAmountVnd,
            LifecycleStatus: invoice.LifecycleStatus.ToString(),
            AuditStatus: invoice.AuditStatus.ToString());
}
