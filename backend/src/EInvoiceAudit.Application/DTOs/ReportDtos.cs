using EInvoiceAudit.Domain.Enums;

namespace EInvoiceAudit.Application.DTOs;

public sealed record ReportSummaryQuery(
    InvoiceDirection? Direction = null,
    DateOnly? FromDate = null,
    DateOnly? ToDate = null);

public sealed record ReportExportQuery(
    InvoiceDirection? Direction = null,
    DateOnly? FromDate = null,
    DateOnly? ToDate = null,
    bool OnlyVerified = true);

public sealed record StatusBreakdownDto(
    string Status,
    int Count,
    decimal TotalAmount);

public sealed record MonthlyTrendPointDto(
    string Month,
    int InvoiceCount,
    decimal TotalBeforeTax,
    decimal TotalVat,
    decimal TotalAmount);

public sealed record TopPartnerDto(
    string PartnerTaxCode,
    string PartnerName,
    int InvoiceCount,
    decimal TotalAmount);

public sealed record PriceAnomalyDto(
    Guid InvoiceId,
    string InvoiceNumber,
    string SerialCode,
    DateOnly IssueDate,
    string SellerTaxCode,
    string SellerName,
    string ItemName,
    decimal CurrentUnitPrice,
    decimal BaselineAveragePrice,
    decimal SpikePercent);

public sealed record ExpiringCertAlertDto(
    string CertificateThumbprint,
    string CertificateSerialNumber,
    string Subject,
    string? CommonName,
    DateTimeOffset NotAfterUtc,
    int DaysRemaining,
    int AlertThresholdDays,
    string Severity);

public sealed record ReportSummaryResponse(
    DateOnly FromDate,
    DateOnly ToDate,
    string? Direction,
    int TotalInvoices,
    decimal TotalBeforeTax,
    decimal TotalVat,
    decimal TotalAmount,
    int UnconvertedInvoiceCount,
    IReadOnlyList<StatusBreakdownDto> TotalsByStatus,
    IReadOnlyList<MonthlyTrendPointDto> MonthlyTrend,
    IReadOnlyList<TopPartnerDto> TopPartners,
    IReadOnlyList<PriceAnomalyDto> PriceAnomalies,
    IReadOnlyList<ExpiringCertAlertDto> ExpiringCertAlerts);

public sealed record ExcelReportRow(
    int Index,
    string Direction,
    string TemplateCode,
    string SerialCode,
    string InvoiceNumber,
    DateOnly IssueDate,
    string SellerTaxCode,
    string SellerName,
    string? BuyerTaxCode,
    string? BuyerName,
    string? Mccqt,
    string CurrencyCode,
    decimal? ExchangeRate,
    decimal TotalAmountOriginal,
    decimal? TotalBeforeTaxVnd,
    decimal? TotalDiscountVnd,
    decimal? TotalVatVnd,
    decimal? TotalAmountVnd,
    string LifecycleStatus,
    string AuditStatus);

public sealed record ExcelReportData(
    string CompanyName,
    string CompanyTaxCode,
    string? Direction,
    DateOnly FromDate,
    DateOnly ToDate,
    bool OnlyVerified,
    DateTimeOffset GeneratedAtUtc,
    IReadOnlyList<ExcelReportRow> Rows);
