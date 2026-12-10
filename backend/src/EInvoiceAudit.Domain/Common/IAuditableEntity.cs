namespace EInvoiceAudit.Domain.Common;

public interface IAuditableEntity
{
    bool Deleted { get; set; }
    DateTimeOffset CreatedDate { get; set; }
    Guid? CreatedUser { get; set; }
    DateTimeOffset? UpdatedDate { get; set; }
    Guid? UpdatedUser { get; set; }
}
