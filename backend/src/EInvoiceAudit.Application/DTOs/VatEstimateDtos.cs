using EInvoiceAudit.Application.Features.TaxRisk;
using EInvoiceAudit.Application.Features.VatEstimate;

namespace EInvoiceAudit.Application.DTOs;

public sealed record VatEstimateQuery(
    int? Year,
    VatPeriodType? PeriodType,
    int? Period = null,
    decimal? VatCarriedForwardVnd = null,
    VatEstimateGroup? Group = null,
    int Page = 1,
    int PageSize = 20);

public sealed record VatEstimateGroupDto(
    string Group,
    int Count,
    decimal VatVnd,
    decimal AmountVnd);

public sealed record VatEstimateReasonCountDto(
    string Group,
    string Reason,
    string Direction,
    int Count);

public sealed record VatEstimateInvoiceDto(
    Guid Id,
    string Direction,
    string TemplateCode,
    string SerialCode,
    string InvoiceNumber,
    DateOnly IssueDate,
    string? PartnerName,
    string? PartnerTaxCode,
    decimal? TotalAmountVnd,
    decimal? TotalVatVnd,
    string AuditStatus,
    string? PaymentMethod,
    string PaymentConfirmationStatus,
    string Group,
    string Reason);

public sealed record VatEstimateResponse(
    int Year,
    string PeriodType,
    int? Period,
    DateOnly FromDate,
    DateOnly ToDate,
    string VatMethod,
    bool VatMethodConfigured,
    bool Applicable,
    decimal CashlessThresholdVnd,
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
    int WarningInvoiceCount,
    IReadOnlyList<VatEstimateGroupDto> Groups,
    IReadOnlyList<VatEstimateReasonCountDto> ReasonCounts,
    string SelectedGroup,
    IReadOnlyList<VatEstimateInvoiceDto> Items,
    int TotalCount,
    int Page,
    int PageSize,
    string Disclaimer,
    string DashboardNote,
    string? NotApplicableReason,
    IReadOnlyList<string> Limitations,
    IReadOnlyList<LegalBasis> LegalBases);
