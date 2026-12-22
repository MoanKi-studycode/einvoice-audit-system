namespace EInvoiceAudit.Domain.Enums;

public enum EmailSyncMessageStatus
{
    IMPORTED,
    DUPLICATE,
    NO_ATTACHMENTS,
    REJECTED,
    TOO_LARGE,
    FAILED
}
