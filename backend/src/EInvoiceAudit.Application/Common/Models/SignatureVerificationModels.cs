namespace EInvoiceAudit.Application.Common.Models;

public sealed record SignerCertificateInfo(
    string Subject,
    string Issuer,
    string SerialNumber,
    string Thumbprint,
    DateTimeOffset NotBeforeUtc,
    DateTimeOffset NotAfterUtc,
    string? CommonName,
    string? TaxCodeInCertificate);

public sealed record SignatureVerificationContext(
    string? CompanyTaxCode,
    string? CompanyLegacyTaxCode)
{
    public static SignatureVerificationContext Empty { get; } = new(null, null);
}

public sealed record SignatureVerificationResult(
    AuditCheckResult Signature,
    AuditCheckResult SigningTime,
    AuditCheckResult CaChain,
    DateTimeOffset? SigningTimeUtc,
    SignerCertificateInfo? SellerCertificate,
    IReadOnlyList<string> Notes)
{
    public IReadOnlyList<AuditCheckResult> Checks => new[] { Signature, SigningTime, CaChain };
}
