using EInvoiceAudit.Domain.Common;
using EInvoiceAudit.Domain.Enums;

namespace EInvoiceAudit.Domain.Entities;

public class EmailSyncLog : AuditableEntity
{
    public const int ErrorCodeMaxLength = 64;

    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CompanyId { get; set; }
    public Guid ConfigId { get; set; }
    public EmailSyncTrigger Trigger { get; set; }
    public EmailSyncRunStatus Status { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public int MessagesScanned { get; set; }
    public int FilesImported { get; set; }
    public int FilesDuplicate { get; set; }
    public int FilesRejected { get; set; }
    public int MessagesFailed { get; set; }
    public int MessagesWithoutAttachments { get; set; }
    public int FilesIgnored { get; set; }
    public string? ErrorCode { get; set; }

    public Company Company { get; set; } = null!;
    public EmailSyncConfig Config { get; set; } = null!;
}
