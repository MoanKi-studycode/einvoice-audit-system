using EInvoiceAudit.Domain.Common;
using EInvoiceAudit.Domain.Enums;

namespace EInvoiceAudit.Domain.Entities;

public class InvoicePaymentConfirmation : AuditableEntity
{
    public const int ReferenceMaxLength = 100;
    public const int NoteMaxLength = 500;

    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CompanyId { get; set; }
    public Guid InvoiceId { get; set; }
    public PaymentConfirmationStatus Status { get; set; }
    public string? Reference { get; set; }
    public DateOnly? PaymentDate { get; set; }
    public string? Note { get; set; }

    public Company Company { get; set; } = null!;
    public Invoice Invoice { get; set; } = null!;
}
