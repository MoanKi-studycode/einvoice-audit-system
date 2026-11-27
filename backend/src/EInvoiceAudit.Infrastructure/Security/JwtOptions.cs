namespace EInvoiceAudit.Infrastructure.Security;

public sealed class JwtOptions
{
    public string Secret { get; set; } = string.Empty;
    public string Issuer { get; set; } = "EInvoiceAuditApi";
    public string Audience { get; set; } = "EInvoiceAuditWeb";
    public int AccessTokenMinutes { get; set; } = 30;
    public int RefreshTokenDays { get; set; } = 7;
}
