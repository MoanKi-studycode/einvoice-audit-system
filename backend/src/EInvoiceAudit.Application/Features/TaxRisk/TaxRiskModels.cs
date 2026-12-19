using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Domain.Enums;

namespace EInvoiceAudit.Application.Features.TaxRisk;

public enum RiskSeverity
{
    HIGH,
    MEDIUM,
    INFO
}

public enum RiskRule
{
    TAX_CASHLESS_SINGLE,
    TAX_SPLIT_INVOICE_DAY,
    TAX_LATE_SIGNING,
    TAX_POST_2025_CANCELLED
}

public enum CancelledSource
{
    SYSTEM,
    GDT_RECONCILIATION
}

public enum UnevaluatedReason
{
    AMOUNT_NOT_CONVERTED,
    SIGNING_TIME_UNAVAILABLE
}

public sealed record LegalBasis(
    string Document,
    string Provision,
    DateOnly EffectiveFrom,
    DateOnly? EffectiveTo,
    string SourceUrl);

public sealed record RiskInvoice(
    Guid Id,
    InvoiceDirection Direction,
    string TemplateCode,
    string SerialCode,
    string InvoiceNumber,
    DateOnly IssueDate,
    DateTimeOffset? SigningTime,
    string? PaymentMethod,
    string SellerTaxCode,
    string SellerName,
    decimal? TotalAmountVnd,
    LifecycleStatus LifecycleStatus,
    AuditStatus AuditStatus)
{
    public CancelledSource? CancelledSource { get; init; }

    public PaymentMethodKind PaymentMethodKind => PaymentMethodClassifier.Classify(PaymentMethod);
}

public sealed record RiskFinding(
    RiskRule Rule,
    RiskSeverity Severity,
    string Message,
    IReadOnlyList<RiskInvoice> Invoices,
    IReadOnlyDictionary<string, string> Metrics,
    IReadOnlyList<LegalBasis> LegalBases)
{
    public string Key => $"{Rule}:{Invoices[0].Id:N}";
}

public sealed record UnevaluatedInvoices(UnevaluatedReason Reason, IReadOnlyList<Guid> InvoiceIds);

public sealed record TaxRiskScanRequest(
    Guid CompanyId,
    CompanySettings Settings,
    DateOnly FromDate,
    DateOnly ToDate,
    InvoiceDirection? Direction);

public sealed record TaxRiskScanResult(
    IReadOnlyList<RiskFinding> Findings,
    IReadOnlyList<UnevaluatedInvoices> Unevaluated);
