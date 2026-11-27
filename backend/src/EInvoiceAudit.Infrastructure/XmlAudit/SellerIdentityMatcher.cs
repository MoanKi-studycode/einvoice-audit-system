using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Application.Common.Text;
using EInvoiceAudit.Domain.Enums;

namespace EInvoiceAudit.Infrastructure.XmlAudit;

public sealed record SellerIdentityMatch(
    AuditCheckStatus Status,
    string Code,
    string Message,
    string? CertificateTaxCode,
    string? CertificateCommonName,
    string? Note);

/// <summary>
/// Matches the signer certificate (<c>UID/userId=MST:...</c>, <c>CN</c>) against <c>NBan/MST</c> and <c>NBan/Ten</c>,
/// including the household-business rule: 12-digit CCCD on the invoice vs 10-digit legacy MST on the certificate
/// (<c>MST_12_TO_10_MAPPED</c>).
/// </summary>
public static partial class SellerIdentityMatcher
{
    public const string MappedNoteCode = "MST_12_TO_10_MAPPED";

    [GeneratedRegex(@"MST\s*[:=]\s*(\d{10}(?:-\d{3})?|\d{12})(?!\d)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CertificateTaxCodeRegex();

    public static string? ExtractTaxCode(X509Certificate2 certificate)
    {
        var match = CertificateTaxCodeRegex().Match(certificate.Subject);
        return match.Success ? match.Groups[1].Value : null;
    }

    public static string? ExtractCommonName(X509Certificate2 certificate)
    {
        var cn = certificate.GetNameInfo(X509NameType.SimpleName, false);
        return string.IsNullOrWhiteSpace(cn) ? null : cn.Trim();
    }

    public static SellerIdentityMatch Match(
        string? sellerTaxCode,
        string? sellerName,
        X509Certificate2 certificate,
        SignatureVerificationContext context)
    {
        var certTaxCode = ExtractTaxCode(certificate);
        var commonName = ExtractCommonName(certificate);
        var seller = TaxCodeNormalizer.Normalize(sellerTaxCode);

        if (certTaxCode is not null && seller is not null)
        {
            if (TaxCodeNormalizer.AreEquivalent(seller, certTaxCode, allowBranchMatch: false))
            {
                return new SellerIdentityMatch(AuditCheckStatus.PASS, "SIGNER_TAX_CODE_MATCHED",
                    "Signer certificate tax code matches the seller tax code.", certTaxCode, commonName, null);
            }

            if (TaxCodeNormalizer.AreEquivalent(seller, certTaxCode, allowBranchMatch: true))
            {
                return new SellerIdentityMatch(AuditCheckStatus.PASS, "SIGNER_BRANCH_TAX_CODE_MATCHED",
                    "Signer certificate belongs to the parent unit of the seller branch.", certTaxCode, commonName,
                    $"BRANCH_TAX_CODE_MATCHED: {seller} -> {certTaxCode}");
            }

            var sellerDigits = TaxCodeNormalizer.DigitLength(seller);
            var certDigits = TaxCodeNormalizer.DigitLength(certTaxCode);
            var isCccdLegacyPair = (sellerDigits == 12 && certDigits == 10) || (sellerDigits == 10 && certDigits == 12);

            if (isCccdLegacyPair)
            {
                var legacyMatched =
                    TaxCodeNormalizer.AreEquivalent(context.CompanyTaxCode, seller, allowBranchMatch: false) &&
                    TaxCodeNormalizer.AreEquivalent(context.CompanyLegacyTaxCode, certTaxCode, allowBranchMatch: false);

                if (legacyMatched)
                {
                    return new SellerIdentityMatch(AuditCheckStatus.PASS, MappedNoteCode,
                        "Household-business 12-digit CCCD mapped to the 10-digit legacy tax code on the certificate (company legacy tax code matched).",
                        certTaxCode, commonName,
                        $"{MappedNoteCode}: {seller} -> {certTaxCode} (legacy tax code matched)");
                }

                if (VietnameseTextNormalizer.NamesMatch(commonName, sellerName))
                {
                    return new SellerIdentityMatch(AuditCheckStatus.PASS, MappedNoteCode,
                        "Household-business 12-digit CCCD mapped to the 10-digit legacy tax code on the certificate (CN matched seller name).",
                        certTaxCode, commonName,
                        $"{MappedNoteCode}: {seller} -> {certTaxCode} (CN matched)");
                }

                return new SellerIdentityMatch(AuditCheckStatus.FAIL, "MST_12_TO_10_MAPPING_FAILED",
                    $"Seller tax code {seller} differs from certificate tax code {certTaxCode} and certificate CN '{commonName}' does not match seller name '{sellerName}'.",
                    certTaxCode, commonName, null);
            }

            return new SellerIdentityMatch(AuditCheckStatus.FAIL, "SIGNER_TAX_CODE_MISMATCH",
                $"Invoice was signed with a certificate issued to tax code {certTaxCode}, not the seller tax code {seller}.",
                certTaxCode, commonName, null);
        }

        if (VietnameseTextNormalizer.NamesMatch(commonName, sellerName))
        {
            return new SellerIdentityMatch(AuditCheckStatus.PASS, "CERT_TAX_CODE_ABSENT_CN_MATCHED",
                "Certificate has no tax code attribute; certificate CN matches the seller name.",
                certTaxCode, commonName, "CERT_TAX_CODE_ABSENT_CN_MATCHED");
        }

        return new SellerIdentityMatch(AuditCheckStatus.WARNING, "SIGNER_TAX_CODE_NOT_IN_CERTIFICATE",
            "Signer certificate does not expose a tax code and its CN does not match the seller name; manual review recommended.",
            certTaxCode, commonName, null);
    }
}
