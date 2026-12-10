using EInvoiceAudit.Domain.Enums;
using EInvoiceAudit.Domain.ValueObjects;

namespace EInvoiceAudit.Application.Common.Models;

public sealed record MathRuleContext(
    InvoiceDirection Direction,
    decimal RoundingTolerance,
    string? CompanyTaxCode,
    string? CompanyLegacyTaxCode)
{
    public const decimal DefaultRoundingTolerance = 1m;
}

public sealed record RelatedInvoiceDirective(
    InvoiceKey OriginalInvoiceKey,
    LifecycleStatus OriginalTargetStatus,
    bool IsReplacement,
    string RelatedInvoiceRefJson);

public sealed record MathRuleResult(
    AuditCheckResult Check,
    RelatedInvoiceDirective? RelatedInvoiceDirective,
    IReadOnlyList<string> Notes);
