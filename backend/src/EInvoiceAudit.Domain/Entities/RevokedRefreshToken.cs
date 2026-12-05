namespace EInvoiceAudit.Domain.Entities;

public class RevokedRefreshToken
{
    public string Jti { get; set; } = string.Empty;
    public Guid UserId { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset RevokedAt { get; set; } = DateTimeOffset.UtcNow;
}
