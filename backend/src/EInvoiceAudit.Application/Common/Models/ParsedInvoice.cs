using EInvoiceAudit.Domain.ValueObjects;

namespace EInvoiceAudit.Application.Common.Models;

public sealed record ParsedParty(
    string? TaxCode,
    string? Name,
    string? Address,
    string? BankAccount);

public sealed record ParsedInvoiceItem(
    int LineNo,
    int Nature,
    string? ItemCode,
    string ItemName,
    string? Unit,
    decimal? Quantity,
    decimal? UnitPrice,
    decimal? DiscountRate,
    decimal? DiscountAmount,
    string? VatRate,
    decimal? VatAmount,
    decimal? LineTotal);

/// <summary>
/// Parsed <c>TTHDLQuan</c> (related invoice information) block for replacement/adjustment invoices.
/// </summary>
public sealed record ParsedRelatedInvoice(
    int? Nature,
    string? RelatedInvoiceType,
    string? TemplateCode,
    string? SerialCode,
    string? InvoiceNumber,
    DateOnly? IssueDate,
    string? Note)
{
    /// <summary>TCHDon = 1 → replacement invoice (hóa đơn thay thế).</summary>
    public bool IsReplacement => Nature == 1;

    /// <summary>TCHDon = 2 → adjustment invoice (hóa đơn điều chỉnh).</summary>
    public bool IsAdjustment => Nature == 2;
}

public sealed record ParsedTotals(
    decimal? TotalBeforeTax,
    decimal? TotalVat,
    decimal? TotalDiscount,
    decimal? TotalAmount,
    string? TotalAmountInWords);

public sealed record ParsedInvoice(
    string? Version,
    string? InvoiceType,
    string TemplateCode,
    string SerialCode,
    string InvoiceNumber,
    DateOnly IssueDate,
    string CurrencyCode,
    decimal ExchangeRate,
    string? LookupCode,
    string? Mccqt,
    string? QrCodeData,
    ParsedParty Seller,
    ParsedParty Buyer,
    IReadOnlyList<ParsedInvoiceItem> Items,
    ParsedTotals Totals,
    ParsedRelatedInvoice? RelatedInvoice,
    bool HasSellerSignature,
    bool HasTaxAuthoritySignature,
    bool IsWrappedInTDiep,
    IReadOnlyList<string> ParseWarnings)
{
    /// <summary>
    /// Cash-register e-invoice (PRD UC-04): <c>KHMSHDon = 2</c> or <c>MCCQT</c> starts with <c>M2-</c>.
    /// These invoices carry ONLY the seller signature and no tax-authority (CQT) signature.
    /// </summary>
    public bool IsCashRegisterInvoice =>
        string.Equals(TemplateCode, "2", StringComparison.Ordinal) ||
        (Mccqt?.StartsWith("M2-", StringComparison.OrdinalIgnoreCase) ?? false);

    public InvoiceKey GetInvoiceKey() => new(Seller.TaxCode ?? string.Empty, TemplateCode, SerialCode, InvoiceNumber);
}
