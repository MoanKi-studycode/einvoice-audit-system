namespace EInvoiceAudit.Domain.Entities;

public class Company
{
    public const string DefaultSettingsJson =
        """{"roundingTolerance": 1, "priceSpikeThresholdPct": 15, "certExpiryAlertDays": [30, 14, 7]}""";

    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public string TaxCode { get; set; } = string.Empty;
    public string? LegacyTaxCode { get; set; }
    public string? Address { get; set; }
    public string SettingsJson { get; set; } = DefaultSettingsJson;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    public ICollection<User> Users { get; set; } = new List<User>();
    public ICollection<Invoice> Invoices { get; set; } = new List<Invoice>();
    public ICollection<ReconciliationSession> ReconciliationSessions { get; set; } = new List<ReconciliationSession>();
}
