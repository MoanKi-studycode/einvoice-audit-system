using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Domain.Enums;

namespace EInvoiceAudit.Application.Common.Interfaces;

public interface IFileSecurityGuard
{
    DetectedFileKind DetectKind(ReadOnlySpan<byte> header);

    ValidatedFile ValidateFile(string fileName, byte[] content);

    Task<ZipExtractionResult> ExtractZipAsync(Stream zipStream, CancellationToken cancellationToken = default);

    Task<ZipExtractionResult> ExtractZipAsync(
        Stream zipStream,
        UploadBatchBudget? batchBudget,
        CancellationToken cancellationToken = default);

    UploadBatchBudget CreateBatchBudget();

    UploadLimitsSnapshot DescribeLimits();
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
    Task<TaxCodeLookupResult> LookupAsync(string taxCode, CancellationToken cancellationToken = default);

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

    AuditStatus DetermineStandaloneStatus(PdfExtractionResult pdf);
}

public interface IXmlAuditEngine
{
    Task<XmlAuditResult> AuditAsync(byte[] xmlContent, XmlAuditContext context, CancellationToken cancellationToken = default);
}
