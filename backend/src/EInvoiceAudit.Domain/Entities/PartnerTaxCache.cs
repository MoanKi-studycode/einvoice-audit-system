using EInvoiceAudit.Domain.Common;

namespace EInvoiceAudit.Domain.Entities;

public class PartnerTaxCache : AuditableEntity
{
    public string TaxCode { get; set; } = string.Empty;
    public string? LegalName { get; set; }
    public string? Address { get; set; }
    public string? RawResponseJson { get; set; }
    public DateTimeOffset FetchedAt { get; set; } = DateTimeOffset.UtcNow;
}
