using EInvoiceAudit.Application.Features.TaxRisk;
using EInvoiceAudit.Domain.Enums;

namespace EInvoiceAudit.Application.Features.VatEstimate;

public enum VatPeriodType
{
    MONTH,
    QUARTER,
    YEAR
}

public enum VatEstimateGroup
{
    OUTPUT,
    OUTPUT_EXCLUDED,
    ELIGIBLE,
    CONFIRMED,
    PENDING,
    EXCLUDED,
    UNEVALUATED
}

public enum VatEstimateReason
{
    OUTPUT,
    INVALID,
    BELOW_THRESHOLD,
    SINGLE_OVER_THRESHOLD,
    SAME_DAY_GROUP,
    CASH_CONFIRMED,
    PENDING_XML,
    MANUAL_REVIEW,
    AMOUNT_NOT_CONVERTED,
    BEFORE_DECREE_181
}

public sealed record VatEstimateInvoice(
    Guid Id,
    InvoiceDirection Direction,
    string TemplateCode,
    string SerialCode,
    string InvoiceNumber,
    DateOnly IssueDate,
    string? PaymentMethod,
    string SellerTaxCode,
    string SellerName,
    string? BuyerTaxCode,
    string? BuyerName,
    decimal? TotalAmountVnd,
    decimal? TotalVatVnd,
    LifecycleStatus LifecycleStatus,
    AuditStatus AuditStatus,
    PaymentConfirmationStatus PaymentConfirmation)
{
    public RiskInvoice ToRiskInvoice() =>
        new(
            Id,
            Direction,
            TemplateCode,
            SerialCode,
            InvoiceNumber,
            IssueDate,
            null,
            PaymentMethod,
            SellerTaxCode,
            SellerName,
            TotalAmountVnd,
            LifecycleStatus,
            AuditStatus)
        {
            PaymentConfirmation = PaymentConfirmation
        };
}

public sealed record ClassifiedVatInvoice(
    VatEstimateInvoice Invoice,
    VatEstimateGroup Group,
    VatEstimateReason Reason);

public sealed record VatEstimateGroupTotal(
    VatEstimateGroup Group,
    int Count,
    decimal VatVnd,
    decimal AmountVnd);

public sealed record VatEstimateResult(
    IReadOnlyList<ClassifiedVatInvoice> Invoices,
    IReadOnlyList<VatEstimateGroupTotal> Groups,
    bool Applicable,
    decimal OutputVatVnd,
    decimal EligibleVatVnd,
    decimal ConfirmedVatVnd,
    decimal PendingVatVnd,
    decimal ExcludedVatVnd,
    decimal CarriedForwardVnd,
    decimal? DeductibleVatVnd,
    decimal? DifferenceVnd,
    decimal? PayableVnd,
    decimal? CreditCarriedForwardVnd,
    decimal? ScenarioDifferenceVnd,
    decimal? ScenarioPayableVnd,
    decimal? ScenarioCreditCarriedForwardVnd,
    int WarningInvoiceCount);
