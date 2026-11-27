namespace EInvoiceAudit.Domain.Entities;

public class PartnerTaxCache
{
    public string TaxCode { get; set; } = string.Empty;
    public string? LegalName { get; set; }
    public string? Address { get; set; }
    public string? RawResponseJson { get; set; }
    public DateTimeOffset FetchedAt { get; set; } = DateTimeOffset.UtcNow;
}
