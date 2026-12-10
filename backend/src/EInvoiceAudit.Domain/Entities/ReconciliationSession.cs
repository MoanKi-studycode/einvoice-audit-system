using EInvoiceAudit.Domain.Common;
using EInvoiceAudit.Domain.Enums;

namespace EInvoiceAudit.Domain.Entities;

public class ReconciliationSession : AuditableEntity
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CompanyId { get; set; }
    public ReconciliationSourceFormat SourceFormat { get; set; }
    public InvoiceDirection Direction { get; set; }
    public DateOnly PeriodFrom { get; set; }
    public DateOnly PeriodTo { get; set; }
    public string SummaryJson { get; set; } = "{}";
    public string DetailsJson { get; set; } = "{}";
    public Guid CreatedBy { get; set; }

    public Company Company { get; set; } = null!;
    public User CreatedByUser { get; set; } = null!;
}
