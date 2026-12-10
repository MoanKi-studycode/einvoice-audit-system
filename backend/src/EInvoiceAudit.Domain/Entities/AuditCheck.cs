using EInvoiceAudit.Domain.Common;
using EInvoiceAudit.Domain.Enums;

namespace EInvoiceAudit.Domain.Entities;

public class AuditCheck : AuditableEntity
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid InvoiceId { get; set; }
    public AuditCheckCode CheckCode { get; set; }
    public AuditCheckStatus Status { get; set; }
    public string Message { get; set; } = string.Empty;
    public string? DetailsJson { get; set; }
    public DateTimeOffset CheckedAt { get; set; } = DateTimeOffset.UtcNow;
    public int RunNo { get; set; } = 1;

    public Invoice Invoice { get; set; } = null!;
}
