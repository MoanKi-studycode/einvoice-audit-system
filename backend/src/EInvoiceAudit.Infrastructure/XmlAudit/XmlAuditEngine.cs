using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.Common.Models;
using EInvoiceAudit.Domain.Enums;

namespace EInvoiceAudit.Infrastructure.XmlAudit;

/// <summary>
/// Orchestrates the XML audit pipeline: Parser → Signature/SigningTime/CA Chain → Math Rules → VietQR Tax Code.
/// </summary>
public sealed class XmlAuditEngine : IXmlAuditEngine
{
    private readonly IXmlInvoiceParser _parser;
    private readonly IXmlSignatureVerifier _signatureVerifier;
    private readonly IMathRuleEngine _mathRuleEngine;
    private readonly IVietQrClient _vietQrClient;

    public XmlAuditEngine(
        IXmlInvoiceParser parser,
        IXmlSignatureVerifier signatureVerifier,
        IMathRuleEngine mathRuleEngine,
        IVietQrClient vietQrClient)
    {
        _parser = parser;
        _signatureVerifier = signatureVerifier;
        _mathRuleEngine = mathRuleEngine;
        _vietQrClient = vietQrClient;
    }

    public async Task<XmlAuditResult> AuditAsync(
        byte[] xmlContent,
        XmlAuditContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        var invoice = _parser.Parse(xmlContent);

        var signatureResult = _signatureVerifier.Verify(
            xmlContent,
            invoice,
            new SignatureVerificationContext(context.CompanyTaxCode, context.CompanyLegacyTaxCode));

        var mathResult = _mathRuleEngine.Evaluate(
            invoice,
            new MathRuleContext(
                context.Direction,
                context.RoundingTolerance,
                context.CompanyTaxCode,
                context.CompanyLegacyTaxCode));

        var taxCodeCheck = await _vietQrClient.VerifySellerAsync(
            invoice.Seller.TaxCode,
            invoice.Seller.Name,
            cancellationToken);

        var checks = new List<AuditCheckResult>
        {
            signatureResult.Signature,
            signatureResult.SigningTime,
            signatureResult.CaChain,
            mathResult.Check,
            taxCodeCheck
        };

        var warnings = new List<string>();
        warnings.AddRange(invoice.ParseWarnings);
        warnings.AddRange(signatureResult.Notes);
        warnings.AddRange(mathResult.Notes);

        var overallStatus = ComputeOverallStatus(checks);

        return new XmlAuditResult(
            Invoice: invoice,
            Checks: checks,
            AuditStatus: overallStatus,
            SigningTimeUtc: signatureResult.SigningTimeUtc,
            SellerCertificate: signatureResult.SellerCertificate,
            RelatedInvoiceDirective: mathResult.RelatedInvoiceDirective,
            Warnings: warnings);
    }

    public static AuditStatus ComputeOverallStatus(IEnumerable<AuditCheckResult> checks)
    {
        var hasWarningOrUnverified = false;
        foreach (var check in checks)
        {
            if (check.Status == AuditCheckStatus.FAIL)
            {
                return AuditStatus.INVALID;
            }

            if (check.Status is AuditCheckStatus.WARNING or AuditCheckStatus.UNVERIFIED_EXTERNAL)
            {
                hasWarningOrUnverified = true;
            }
        }

        return hasWarningOrUnverified ? AuditStatus.WARNING : AuditStatus.VERIFIED;
    }
}
