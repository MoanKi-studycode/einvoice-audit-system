using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Application.Features.TaxRisk;
using EInvoiceAudit.Domain.Enums;

namespace EInvoiceAudit.Application.DTOs;

public sealed record TaxRiskRadarQuery(
    InvoiceDirection? Direction = null,
    DateOnly? FromDate = null,
    DateOnly? ToDate = null,
    RiskSeverity? Severity = null,
    RiskRule? RuleCode = null,
    bool IncludeInputNumberGaps = false,
    int Page = 1,
    int PageSize = 20);

public sealed record RiskInvoiceDto(
    Guid Id,
    string Direction,
    string TemplateCode,
    string SerialCode,
    string InvoiceNumber,
    DateOnly IssueDate,
    string SellerTaxCode,
    string SellerName,
    decimal? TotalAmountVnd,
    string LifecycleStatus,
    string AuditStatus);

public sealed record RiskFindingDto(
    string Key,
    string RuleCode,
    string Severity,
    string Message,
    IReadOnlyList<RiskInvoiceDto> Invoices,
    IReadOnlyDictionary<string, string> Metrics,
    IReadOnlyList<NumberRange> NumberRanges,
    IReadOnlyList<LegalBasis> LegalBases);

public sealed record TaxRiskKpiDto(
    int TotalFindings,
    decimal ReviewAmountVnd,
    int SigningAndCashlessCount,
    int SplitGroupCount);

public sealed record UnevaluatedInvoicesDto(string Reason, int InvoiceCount);

public sealed record RiskThresholdsDto(
    decimal CashlessThresholdVnd,
    string WorkingWeek,
    IReadOnlyList<DateOnly> PublicHolidays,
    decimal ReplacedAdjustedRatioThresholdPct,
    TimeOnly OfficeHoursStart,
    TimeOnly OfficeHoursEnd,
    decimal OffHoursRatioThresholdPct)
{
    public static RiskThresholdsDto From(RiskSettings settings) =>
        new(
            settings.CashlessThresholdVnd,
            settings.WorkingWeek.ToString(),
            settings.PublicHolidays,
            settings.ReplacedAdjustedRatioThresholdPct,
            settings.OfficeHoursStart,
            settings.OfficeHoursEnd,
            settings.OffHoursRatioThresholdPct);
}

public sealed record UpdateRiskThresholdsRequest(
    decimal? CashlessThresholdVnd,
    WorkingWeek? WorkingWeek,
    IReadOnlyList<DateOnly>? PublicHolidays,
    decimal? ReplacedAdjustedRatioThresholdPct,
    TimeOnly? OfficeHoursStart,
    TimeOnly? OfficeHoursEnd,
    decimal? OffHoursRatioThresholdPct);

public sealed record TaxRiskRadarResponse(
    DateOnly FromDate,
    DateOnly ToDate,
    TaxRiskKpiDto Kpis,
    IReadOnlyList<RiskFindingDto> Items,
    int TotalCount,
    int Page,
    int PageSize,
    IReadOnlyList<UnevaluatedInvoicesDto> Unevaluated,
    decimal PriceSpikeThresholdPct,
    RiskThresholdsDto Thresholds);
