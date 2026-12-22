using EInvoiceAudit.Domain.Common;
using EInvoiceAudit.Domain.Enums;

namespace EInvoiceAudit.Domain.Entities;

public class EmailSyncMessage : AuditableEntity
{
    public const int MessageIdMaxLength = 500;
    public const int SenderMaxLength = 320;
    public const int SubjectMaxLength = 300;
    public const int ErrorCodeMaxLength = 64;

    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CompanyId { get; set; }
    public Guid ConfigId { get; set; }
    public Guid LogId { get; set; }
    public string Folder { get; set; } = string.Empty;
    public long UidValidity { get; set; }
    public long Uid { get; set; }
    public string? MessageId { get; set; }
    public string? Sender { get; set; }
    public string? Subject { get; set; }
    public DateTimeOffset? SentAt { get; set; }
    public long SizeBytes { get; set; }
    public EmailSyncMessageStatus Status { get; set; }
    public int Attempts { get; set; }
    public string? ErrorCode { get; set; }
    public int FilesImported { get; set; }
    public int FilesDuplicate { get; set; }
    public int FilesRejected { get; set; }
    public int FilesIgnored { get; set; }
    public string? ResultJson { get; set; }

    public Company Company { get; set; } = null!;
    public EmailSyncConfig Config { get; set; } = null!;
    public EmailSyncLog Log { get; set; } = null!;
}
