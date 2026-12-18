namespace EInvoiceAudit.Application.Common.Models;

public sealed record PdfExtractionResult(
    bool HasExtractableText,
    int PageCount,
    string RawText,
    string? SellerTaxCode,
    string? TemplateCode,
    string? SerialCode,
    string? InvoiceNumber,
    DateOnly? IssueDate,
    decimal? TotalAmount,
    string? Mccqt,
    string? LookupCode,
    IReadOnlyList<string> Notes,
    bool IsUnreadable = false,
    PdfBuyerBlock? Buyer = null,
    IReadOnlyList<PdfLineItem>? LineItems = null)
{
    public bool HasPairingKey =>
        !string.IsNullOrWhiteSpace(SellerTaxCode) &&
        !string.IsNullOrWhiteSpace(SerialCode) &&
        !string.IsNullOrWhiteSpace(InvoiceNumber);
}

public sealed record PdfBuyerBlock(string? TaxCode, IReadOnlyList<string> Names);

public sealed record PdfLineItem(decimal Quantity, decimal UnitPrice, decimal LineTotal);

public sealed record PdfCrossCheckOutcome(
    AuditCheckResult Check,
    bool RequiresManualReview);
