namespace EInvoiceAudit.Domain.Entities;

public class LoginThrottle
{
    public string ThrottleKey { get; set; } = string.Empty;
    public int FailureCount { get; set; }
    public DateTimeOffset WindowStartedAt { get; set; }
    public DateTimeOffset? LockedUntil { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
