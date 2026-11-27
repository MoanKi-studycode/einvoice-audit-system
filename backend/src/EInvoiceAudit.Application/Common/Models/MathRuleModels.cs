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

/// <summary>
/// Instruction produced from <c>TTHDLQuan</c>: which original invoice must change lifecycle status.
/// </summary>
public sealed record RelatedInvoiceDirective(
    InvoiceKey OriginalInvoiceKey,
    LifecycleStatus OriginalTargetStatus,
    bool IsReplacement,
    string RelatedInvoiceRefJson);

public sealed record MathRuleResult(
    AuditCheckResult Check,
    RelatedInvoiceDirective? RelatedInvoiceDirective,
    IReadOnlyList<string> Notes);
