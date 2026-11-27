namespace EInvoiceAudit.Domain.Enums;

public enum AuditStatus
{
    VERIFIED,
    PENDING_XML,
    WARNING,
    INVALID,
    MANUAL_REVIEW
}
