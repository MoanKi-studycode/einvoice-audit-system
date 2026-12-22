namespace EInvoiceAudit.Domain.Enums;

public enum EmailSyncRunStatus
{
    QUEUED,
    RUNNING,
    SUCCEEDED,
    PARTIAL,
    FAILED,
    INTERRUPTED
}
