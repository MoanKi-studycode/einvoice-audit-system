using EInvoiceAudit.Domain.Enums;

namespace EInvoiceAudit.Application.Common.Models;

public sealed record XmlAuditContext(
    InvoiceDirection Direction,
    string? CompanyTaxCode,
    string? CompanyLegacyTaxCode,
    decimal RoundingTolerance = MathRuleContext.DefaultRoundingTolerance);

public sealed record XmlAuditResult(
    ParsedInvoice Invoice,
    IReadOnlyList<AuditCheckResult> Checks,
    AuditStatus AuditStatus,
    DateTimeOffset? SigningTimeUtc,
    SignerCertificateInfo? SellerCertificate,
    RelatedInvoiceDirective? RelatedInvoiceDirective,
    IReadOnlyList<string> Warnings);
