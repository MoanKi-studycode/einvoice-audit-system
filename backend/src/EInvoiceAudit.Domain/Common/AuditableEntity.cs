namespace EInvoiceAudit.Domain.Common;

public abstract class AuditableEntity : IAuditableEntity
{
    public bool Deleted { get; set; }
    public DateTimeOffset CreatedDate { get; set; } = DateTimeOffset.UtcNow;
    public Guid? CreatedUser { get; set; }
    public DateTimeOffset? UpdatedDate { get; set; }
    public Guid? UpdatedUser { get; set; }

    public void MarkDeleted() => Deleted = true;
}
