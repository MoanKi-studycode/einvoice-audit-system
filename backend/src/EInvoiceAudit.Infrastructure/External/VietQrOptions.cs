namespace EInvoiceAudit.Infrastructure.External;

public sealed class VietQrOptions
{
    public string BaseUrl { get; set; } = "https://api.vietqr.io/v2/business";
    public int TimeoutSeconds { get; set; } = 5;
    public int CacheTtlDays { get; set; } = 30;
}
