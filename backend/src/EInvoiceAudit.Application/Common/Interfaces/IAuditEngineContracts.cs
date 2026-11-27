using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Domain.Enums;

namespace EInvoiceAudit.Application.Common.Interfaces;

public interface IFileSecurityGuard
{
    DetectedFileKind DetectKind(ReadOnlySpan<byte> header);

    /// <summary>
    /// Validates size limits + magic bytes and ensures the extension is not spoofed.
    /// Throws <see cref="Domain.Exceptions.SecurityValidationException"/> on violation.
    /// </summary>
    ValidatedFile ValidateFile(string fileName, byte[] content);

    /// <summary>
    /// Streams ZIP entries while enforcing entry-count / uncompressed-size limits and Zip Slip protection.
    /// </summary>
    Task<ZipExtractionResult> ExtractZipAsync(Stream zipStream, CancellationToken cancellationToken = default);
}

public interface IXmlInvoiceParser
{
    ParsedInvoice Parse(byte[] xmlContent);
}

public interface IXmlSignatureVerifier
{
    SignatureVerificationResult Verify(byte[] xmlContent, ParsedInvoice invoice, SignatureVerificationContext context);
}

public interface IMathRuleEngine
{
    MathRuleResult Evaluate(ParsedInvoice invoice, MathRuleContext context);
}

public interface IVietQrClient
{
    /// <summary>Looks up ONLY the tax code (30-day cache first, then VietQR API).</summary>
    Task<TaxCodeLookupResult> LookupAsync(string taxCode, CancellationToken cancellationToken = default);

    /// <summary>Builds the <c>TAX_CODE</c> audit check by comparing the registered legal name with the seller name.</summary>
    Task<AuditCheckResult> VerifySellerAsync(string? sellerTaxCode, string? sellerName, CancellationToken cancellationToken = default);
}

public interface IPartnerTaxCacheRepository
{
    Task<PartnerTaxCacheEntry?> GetAsync(string taxCode, CancellationToken cancellationToken = default);
    Task UpsertAsync(PartnerTaxCacheEntry entry, CancellationToken cancellationToken = default);
}

public interface IPdfParser
{
    PdfExtractionResult Extract(byte[] pdfContent);
}

public interface IPdfXmlCrossChecker
{
    PdfCrossCheckOutcome CrossCheck(PdfExtractionResult pdf, ParsedInvoice xmlInvoice, decimal roundingTolerance);

    /// <summary>
    /// Status for a PDF uploaded without XML: <c>PENDING_XML</c> when a pairing key was extracted,
    /// otherwise <c>MANUAL_REVIEW</c> (scanned / image-only PDF).
    /// </summary>
    AuditStatus DetermineStandaloneStatus(PdfExtractionResult pdf);
}

public interface IXmlAuditEngine
{
    Task<XmlAuditResult> AuditAsync(byte[] xmlContent, XmlAuditContext context, CancellationToken cancellationToken = default);
}
