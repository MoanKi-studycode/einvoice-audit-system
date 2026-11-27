namespace EInvoiceAudit.Infrastructure.Storage;

public sealed class MinioOptions
{
    public string Endpoint { get; set; } = "localhost:9000";
    public string AccessKey { get; set; } = "minioadmin";
    public string SecretKey { get; set; } = "change_me_minio_secret";
    public string Bucket { get; set; } = "einvoice-files";
    public bool UseSsl { get; set; }
}
