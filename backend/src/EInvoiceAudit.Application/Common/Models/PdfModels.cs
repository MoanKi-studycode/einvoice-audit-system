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
    IReadOnlyList<string> Notes)
{
    /// <summary>
    /// True when the PDF contains enough text to build a pairing key
    /// (seller tax code + serial + invoice number).
    /// </summary>
    public bool HasPairingKey =>
        !string.IsNullOrWhiteSpace(SellerTaxCode) &&
        !string.IsNullOrWhiteSpace(SerialCode) &&
        !string.IsNullOrWhiteSpace(InvoiceNumber);
}

public sealed record PdfCrossCheckOutcome(
    AuditCheckResult Check,
    bool RequiresManualReview);
