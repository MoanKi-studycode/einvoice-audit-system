using EInvoiceAudit.Domain.Enums;

namespace EInvoiceAudit.Application.Common.Models;

/// <summary>
/// Result of a single audit layer (maps 1-to-1 to an <c>audit_checks</c> row).
/// </summary>
public sealed record AuditCheckResult(
    AuditCheckCode Code,
    AuditCheckStatus Status,
    string Message,
    IReadOnlyDictionary<string, string?>? Details = null)
{
    public static AuditCheckResult Pass(AuditCheckCode code, string message, IReadOnlyDictionary<string, string?>? details = null)
        => new(code, AuditCheckStatus.PASS, message, details);

    public static AuditCheckResult Warning(AuditCheckCode code, string message, IReadOnlyDictionary<string, string?>? details = null)
        => new(code, AuditCheckStatus.WARNING, message, details);

    public static AuditCheckResult Fail(AuditCheckCode code, string message, IReadOnlyDictionary<string, string?>? details = null)
        => new(code, AuditCheckStatus.FAIL, message, details);

    public static AuditCheckResult Unverified(AuditCheckCode code, string message, IReadOnlyDictionary<string, string?>? details = null)
        => new(code, AuditCheckStatus.UNVERIFIED_EXTERNAL, message, details);
}
